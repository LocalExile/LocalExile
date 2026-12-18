using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    sealed record MinionDeathHit(GameArea Area, int Epoch, int Physical, double At);
    static readonly RuleTable<Player, Queue<MinionDeathHit>> MinionDeathHits = new();

    static void OwnedMinionDeathEffectsLocked(Player player, GolemState.Golem dead, double now, bool nativeDeath = false)
    {
        if (dead.DeathEffectsApplied || !GolemCurrent(player, dead) || player.PlayerLife == 0 || InTown(player)
            || dead.Definition.Kind is ItemHarbingerFamily or "DoedresEffigy" or VolatileAnomalyFamily
                or "SkitterCold" or "SkitterLightning" or "SkitterFire"
            || SpectreGroundHex(dead.Definition.Kind) is not null) return;
        dead.DeathEffectsApplied = true;
        player.RecentEvents.Record(StatConditions.OwnedMinionDied, now);
        int nearbyFrenzy = dead.Monster.Effects[Stat.GrantXFrenzyChargesToNearbyAlliesOnDeath];
        if (nearbyFrenzy > 0)
            GrantNearbyChargesLocked(player, dead.Monster.Walk.Position(now), now, NearbyChargeRadius,
                new(ChargeType.Frenzy, nearbyFrenzy, "nearby minion death"), includeOwner: true, exceptFighter: dead.Id);
        RaiseDeathRuleEvent(player, "minion", dead.Monster);
        int nearbyRecovery = dead.Monster.Effects[Stat.UniqueNearbyAlliesRecoverPermyriadMaxLifeOnDeath];
        if (nearbyRecovery > 0)
            RecoverAlliesOnDeath(player, dead.Monster.Walk.Position(now), now,
                dead.Monster.MaxLife * (double)nearbyRecovery / 10000, includeOwner: true);
        var stats = PlayerStatValues(player);
        RecoverSurvivingMinionsOnDeathLocked(player, dead.Id, stats);

        MarionetteDeathExplosionLocked(player, dead, now);
        MinionDeathGroundLocked(player, dead, stats, now);
        if (nativeDeath && dead.Definition.Kind == "Spectre") PlaceNativeSpectreDeathGround(player, dead, now);
        int physical = GolemStat(stats, Stat.PhysicalDamageTakenOnMinionDeath);
        if (physical > 0)
            MinionDeathHits.GetOrCreateValue(player).Enqueue(new(player.Area, player.ProjectileEpoch, physical, now));
    }

    static void RecoverSurvivingMinionsOnDeathLocked(Player player, uint deadId, IReadOnlyDictionary<uint, int> stats)
    {
        int recovery = GolemStat(stats, Stat.MinionRecoverPctMaximumLifeOnMinionDeath);
        if (recovery <= 0 || player.PlayerLife == 0 || InTown(player)) return;
        foreach (var minion in player.Minions.All)
            if (minion.Id != deadId && OwnedFighter(player, minion.Id) is { } survivor)
                RecoverMinionLifeLocked(player, survivor, (long)survivor.Monster.MaxLife * recovery / 100);
    }

    static void PlaceNativeSpectreDeathGround(Player player, GolemState.Golem dead, double now)
    {
        int effect = dead.Monster.Variety?.GrantedEffects?.FirstOrDefault(effect => effect is 5682 or 5686) ?? 0;
        if (effect == 0) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, dead.Monster.Level).Stats;
        int Own(uint key) => stats.GetValueOrDefault(key);
        var type = effect == 5682 ? DamageType.Fire : DamageType.Chaos;
        int variation = Own(type == DamageType.Fire ? Stat.GroundFireArtVariation : Stat.GroundCausticArtVariation);
        if (GroundKindOf(type == DamageType.Fire ? "Fire" : "CausticCloud", variation) is not { ArtCells: > 0 } ground) return;
        int perMinute = Own(type == DamageType.Fire ? Stat.BaseFireDamageToDealPerMinute : Stat.BaseChaosDamageToDealPerMinute);
        int Area(uint key) => Own(key) + dead.Monster.Effects[key];
        double radius = SkillArea.Radius((int)Math.Round(ground.ArtCells), Area, spell: true);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => dead.Monster.Effects[key], Own);
        System.Diagnostics.Debug.Assert(Own(Stat.CastOnDeathPct) == 100 && perMinute > 0);
        PlaceMinionDamageGround(player, dead, now, ProjectileSession.Vector(dead.Monster.Walk.Position(now)),
            type, perMinute / 60d, radius, seconds, variation);
    }

    static void MarionetteDeathExplosionLocked(Player player, GolemState.Golem minion, double now)
    {
        var body = minion.Monster;
        int variety = body.Variety?.Row ?? -1;
        if (!body.Dead || body.Life != 0 || minion.Definition.Kind != "Spectre" || variety is not (10191 or 10192)) return;
        bool scorch = variety == 10192;
        var at = body.Walk.Position(now);
        double radius = MinionFireRadius(minion, 22);
        var damage = DamagePacket.Empty;
        double basis = body.MaxLife * .05 * LoyalFewDamageDealt(player, minion.Player, now)
            * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        foreach (var type in new[] { DamageType.Physical, DamageType.Fire, DamageType.Lightning })
        {
            double amount = basis * MinionAreaDamageFactor(body, type, minion.Own);
            damage = damage.Add(type, new(amount, amount));
        }
        int extraChaosPct = body.Effects[Stat.NonChaosDamageToAddAsChaosDamagePct];
        if (extraChaosPct > 0)
        {
            double extraChaos = basis * 3 * (extraChaosPct / 100d) * MinionAreaDamageFactor(body, DamageType.Chaos, minion.Own);
            if (extraChaos > 0) damage = damage.Add(DamageType.Chaos, new(extraChaos, extraChaos));
        }
        if (damage.IsZero) return;
        var random = AreaRng(player);
        var penetration = Penetration.Of(body.Effects.Stats, Stats, attack: false);
        int Attacker(uint key) => key == Stat.VirtualAlwaysInflictScorch ? 1 : body.Effects[key];
        foreach (var (id, target) in player.Area.MonstersNear(at, radius + 8).ToArray())
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.Asleep
                || Dist(at, target.Walk.Position(now)) > radius + LivingCollision.Size(target)) continue;
            var mitigated = MitigateMonsterHit(target, damage, now, penetration,
                cannotPenetrateOrIgnore: body.Effects[Stat.CannotPenetrateOrIgnoreElementalResistances], random: random);
            int taken = MonsterTakesMitigated(target, mitigated, spell: false, now);
            var impale = MinionExplosionImpaleContact(minion, target, damage, now, random);
            if (taken <= 0 || !CommitMinionFireDamage(player, id, target, taken, at, now, "Dark Marionette", minion,
                impale: impale, breakdown: mitigated)
                || target.Dead || !scorch || mitigated.MinTotal <= 0) continue;
            foreach (var (ailment, instance) in AlternateAilmentsOnHitLocked(target, mitigated.Scale(taken / mitigated.MinTotal),
                critical: false, now, Attacker, random, source: minion.Id))
                player.Minions.OutputQueue.Add(new(AlternateAilmentBuff(id, ailment, (int)instance.Magnitude, minion.Id),
                    "Dark Marionette scorch", id, target));
        }
    }

    static void MinionDeathGroundLocked(Player player, GolemState.Golem dead, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int chaos = GolemStat(stats, Stat.MinionCausticCloudOnDeathMaximumLifePerMinuteToDealAsChaosDamagePct);
        int fire = GolemStat(stats, Stat.MinionFireCloudOnDeathMaximumLifePerMinuteToDealAsFireDamagePct);
        if (chaos > 0) Place(DamageType.Chaos, chaos, "MonsterCausticCloudOnDeath", Stat.MonsterCausticCloudOnDeathBaseAreaOfEffectRadius);
        if (fire > 0) Place(DamageType.Fire, fire, "MonsterGroundFireOnDeath1", Stat.MonsterGroundFireOnDeathBaseAreaOfEffectRadius);

        void Place(DamageType type, int perMinute, string nativeGround, uint radiusStat)
        {
            var effects = dead.Monster.Effects;
            int Get(uint stat) => effects[stat];
            if (ItemsFor(player).Mods.ById(nativeGround) is not { } basis) return;
            // The belt records store damage only. The corresponding native death grounds supply the geometry and lifetime.
            int radius = basis.Stats.FirstOrDefault(stat => stat.Id == radiusStat)?.Min ?? 0;
            int duration = basis.Stats.FirstOrDefault(stat => stat.Id == Stat.MonsterGroundEffectOnDeathBaseDurationMs)?.Min ?? 0;
            double seconds = SkillDurationModifiers.Seconds(duration, _ => 0, Get);
            PlaceMinionDamageGround(player, dead, now, ProjectileSession.Vector(dead.Monster.Walk.Position(now)),
                type, dead.Monster.MaxLife * perMinute / 6000d, SkillArea.Radius(radius, Get, spell: true), seconds);
        }
    }

    static void PlaceMinionDamageGround(Player player, GolemState.Golem minion, double now, ProjectileVector position,
        DamageType type, double baseDps, double radius, double seconds, int variation = 0)
    {
        int Get(uint stat) => minion.Monster.Effects[stat];
        if (seconds <= 0 || radius <= 0 || baseDps <= 0 || DamageStats.ProhibitedOverTime(type, Get)) return;
        var (_, unitDps, increase) = MinionHazardDamage(player, minion, now, baseDps, area: true);
        bool burning = type == DamageType.Fire;
        double increased = (double)increase + Get(Stat.DamageOverTimePlusPct) +
            (burning ? Get(Stat.FireDamagePlusPct) + Get(Stat.BurnDamagePlusPct) + Get(Stat.FireDamageOverTimePlusPct)
                : Get(Stat.ChaosDamagePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct));
        double dotMultiplier = Get(Stat.DotMultiplierPlus) + Get(burning ? Stat.FireDotMultiplierPlus : Stat.ChaosDotMultiplierPlus);
        double dps = unitDps * Math.Max(0, 1 + increased / 100) * Math.Max(0, 1 + dotMultiplier / 100)
            * Math.Max(0, 1 + Get(Stat.SupportEfficacyDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.SupportRapidDecayDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(burning ? Stat.SupportBurningDamagePlusPctFinal : Stat.SupportVoidManipulationChaosDamagePlusPctFinal) / 100d)
            * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        if (dps <= 0) return;
        ProjectilesFor(player).PlaceDamageGround(position, radius, seconds, type, dps, ProjectileRuntime.Time(now),
            variation, loot: KillLootSupport.Read(SupportedSkill(player, minion.Source).Stats));
    }

    // A minion can die while a hit aimed at its owner is still being allocated. Apply the self-hit only after
    // the enclosing contact has published its own life and resource updates.
    static async Task RunMinionDeathHits(Player player)
    {
        if (!MinionDeathHits.TryGetValue(player, out var hits)) return;
        uint life, mana;
        bool changed;
        int deathEpoch;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
            life = player.PlayerLife; mana = player.PlayerMana;
            uint shield = player.EnergyShield.Current;
            while (hits.TryDequeue(out var hit))
            {
                if (player.PlayerLife == 0 || hit.Area != player.Area || hit.Epoch != player.ProjectileEpoch) continue;
                ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Physical, hit.Physical, hit.Physical), hit.At);
            }
            MinionDeathHits.Remove(player);
            changed = life != player.PlayerLife || mana != player.PlayerMana || shield != player.EnergyShield.Current;
            deathEpoch = player.IncomingHitEpoch;
            player.Frames.Area?.Life.Changed(player);
            if (player.PlayerLife > 0) ReleaseDamageTakenTriggers(player, ProjectilesFor(player));
        }
        if (life > 0 && player.PlayerLife == 0)
            await PlayerDiedAtEpoch(player, "death from minion death damage", deathEpoch);
        else if (changed && player.Frames.Area is null && !player.Closed && !player.LeavingArea)
        {
            if (life != player.PlayerLife)
                await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "life after minion death");
            await SendPlayerMana(player, "resources after minion death");
        }
    }
}
