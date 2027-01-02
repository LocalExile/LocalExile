using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using Progression = GameServer.Core.World.Progression;

public static partial class Game
{
    static readonly ConditionalWeakTable<Player, ConcurrentQueue<Func<Task>>> MinionKillAfterwards = new();

    // Call in the admitted contact transaction, before any network await. There is no deferred Game kill closure.
    static void CommitMinionHitLocked(Player player, uint id, SpawnedMonster monster, MonsterHit hit, int damage,
        double now, string by, StunHit? stun = null, SpawnedMonster? source = null, IReadOnlyDictionary<uint, int>? skill = null,
        GolemState.Golem? fighter = null, bool damageOverTime = false, bool secondary = false, uint slayer = 0, bool destroyCorpse = false)
    {
        if (!damageOverTime && hit.Life > 0 && monster.Hostile && !monster.Contagion.Idle)
            ContagionSpreadOnHitLocked(player, monster, now);
        OwnedKillLocked(monster, hit.Life);
        int minionGearIiq = 0, minionGearIir = 0;
        if (monster.Hostile && fighter is not null && ReferenceEquals(source, fighter.Monster))
        {
            if (!damageOverTime) CurseCharges(player, monster, death: false, now, fighter);
            if (!damageOverTime && stun is { Damage: > 0, Blocked: false } contact && HasMinionChargeSources(fighter))
                stun = WithMinionItemStun(player, fighter, contact, now);
            if (hit.Life == 0)
            {
                RecoverMinionLifeLocked(player, fighter, (monster.CurseStatsAtDeath ?? monster.ExistingCurses?.StatsAt(now))
                    ?.GetValueOrDefault(Stat.LifeGrantedWhenKilled) ?? 0);
                minionGearIiq = Math.Max(0, fighter.Monster.Effects[Stat.BaseItemFoundQuantityPlusPct]);
                var effects = fighter.Monster.Effects;
                long rarity = effects[Stat.BaseItemFoundRarityPlusPct];
                if (!damageOverTime && !secondary && fighter.Definition.Kind == "Clone")
                {
                    if (monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(now))
                        rarity += effects[Stat.KilledMonsterDroppedItemRarityPlusPctWhenShocked];
                    if (monster.FrozenAtDeath ?? monster.Ailments.FrozenAtDeath(now))
                        rarity += effects[Stat.KilledMonsterDroppedItemRarityPlusPctWhenFrozen];
                }
                minionGearIir = Math.Max(0, ActorScale.Saturate(rarity));
                if (fighter.Definition.Kind == "AnimatedGuardian")
                    DirectGuardianKills.AddOrUpdate(monster, fighter);
                ApplyMinionOnKillLocked(player, fighter, monster, monster.Walk.Position(now), now);
            }
        }
        else if (hit.Life == 0 && monster.Hostile && source is { IsAlliedCompanion: true }
            && ReferenceEquals(player.Companion?.Monster, source))
        {
            minionGearIir = Math.Max(0, source.Effects[Stat.BaseItemFoundRarityPlusPct]);
            // The drop roll already includes the owner's rarity. Count a shared Kingmaker only once.
            if (minionGearIir > 0 && SelfAllyFortificationBonusLocked(player, now).KingmakerIir is > 0 and var ownerIir)
            {
                int allyIir = MinionAllyFortificationLocked(player, null, source.Walk.Position(now), now, source.ObjectId).KingmakerIir;
                minionGearIir = Math.Max(0, minionGearIir - Math.Min(ownerIir, allyIir));
            }
        }
        if (!damageOverTime && monster.Hostile && source is not null
            && (ReferenceEquals(source, fighter?.Monster) || player.Minions.Owns(source.ObjectId, source)))
            LeechFromMinionDamageLocked(player, monster, damage, now, fighter?.Player,
                fighter is { Definition.Kind: "Zombie" } && ReferenceEquals(source, fighter.Monster));
        CommitAcceptedHitLocked(player, id, monster, hit, damage, now, by, playerKill: false, stun: stun, skill: skill,
            damageOverTime: damageOverTime,
            extraKillIiq: minionGearIiq, extraKillIir: minionGearIir, killerId: slayer != 0 ? slayer : fighter?.Id ?? source?.ObjectId ?? 0, destroyCorpse: destroyCorpse);
        if (!damageOverTime && monster.Hostile && fighter is not null && ReferenceEquals(source, fighter.Monster))
            ReleaseIntuitiveLinkLocked(player, fighter, monster.Walk.Position(now), now);
        if (hit.Life == 0 && !secondary && monster.Hostile && fighter is not null && ReferenceEquals(source, fighter.Monster))
        {
            if (!damageOverTime && fighter.Definition.Kind == "Zombie")
                ResolveZombieKillExplosionLocked(player, id, monster, fighter, now);
            if (fighter.Definition.Kind == "AnimatedGuardian" && (monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(now)))
            {
                int percent = fighter.Monster.Effects[Stat.ShockedEnemiesExplodeForPctLifeAsLightningDamage];
                ResolveOwnedKillExplosionLocked(player, id, monster, fighter.Monster, now, DamageType.Lightning, percent,
                    LightningExplosionAo, "guardian lightning kill explosion", KillExplosionRadius, fighter);
            }
            if (!damageOverTime && !monster.CorpseConsumed)
            {
                var own = skill ?? fighter.Own;
                int annihilation = own.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillingBlowChancePct);
                var rng = AreaRng(player);
                if (annihilation > 0 && RandomRolls.Chance(annihilation, 100, rng))
                {
                    var element = (DamageType)rng.Next((int)DamageType.Lightning, (int)DamageType.Fire + 1);
                    string art = element switch
                    {
                        DamageType.Fire => HinekoraExplosionAo,
                        DamageType.Cold => ColdExplosionAo,
                        _ => LightningExplosionAo,
                    };
                    ResolveOwnedKillExplosionLocked(player, id, monster, fighter.Monster, now, element, 10,
                        art, "minion Annihilation explosion", KillExplosionRadius, fighter);
                }
            }
        }
        if (hit.Life == 0 && source is not null)
            ResolveCursedMinionKillLocked(player, id, monster, source, skill, now,
                minion: fighter is not null || player.Minions.Owns(source.ObjectId, source));
        if (hit.Life == 0 && !damageOverTime && monster.Hostile && fighter is not null && ReferenceEquals(source, fighter.Monster))
        {
            if (fighter.Definition.Kind == "Spectre")
                SpectreSoulEaterOnKillLocked(player, fighter, now);
            if (skill is not null)
                MinionDevourKillingBlowLocked(player, fighter, id, monster, skill, now);
        }
    }

    static StunHit WithMinionItemStun(Player player, GolemState.Golem fighter, StunHit hit, double now)
    {
        // A successful stun may not start a new flinch. Preserve the summon support's
        // callback and roll only the fighter's own equipment on the same confirmation.
        return hit with { OnStun = hit.OnStun + (() =>
        {
            if (WatchesItemEvent(fighter, GearCondition.StunnedEnemy))
                MinionItemEvents.GetOrCreateValue(fighter).Record(StatConditions.StunnedEnemy, now);
            ApplyMinionItemCharges(player, fighter, new ChargeEvent.Stun(hit.Melee),
                MinionWeaponProfile(player, fighter), now, AreaRng(player));
        }) };
    }

    static void ApplyMinionOnKillLocked(Player player, GolemState.Golem fighter, SpawnedMonster victim,
        (int X, int Y) at, double now)
    {
        if (!fighter.Monster.Dead && fighter.Monster.Life > 0)
            RecordMinionItemKill(fighter, now, victim.CursedAtDeath);
        if (fighter.Definition.Kind == "AnimatedGuardian" && !fighter.Monster.Dead && fighter.Monster.Life != 0
            && fighter.Gear.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesOnKill) > 0)
            SpreadPoisonFromKill(player, victim, at, now, bino: true,
                regenerates: fighter.Gear.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyAlliesAs200LifeRegenerationPerSecondOnKill) > 0,
                stats: name => fighter.Monster.Effects[name], playerInflicted: false,
                loot: KillLootSupport.Read(fighter.Monster.Effects.Stats));
        CurseCharges(player, victim, death: true, now, fighter);
        // Equipment and Ice Bite use the death snapshot, including secondary kills.
        if (HasMinionItemStats(fighter) || fighter.Definition.Kind == "AnimatedGuardian"
            || fighter.Monster.Effects[Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct] != 0)
        {
            var killed = new ChargeEvent.Kill(victim.Rarity, victim.FrozenAtDeath ?? victim.Ailments.FrozenAtDeath(now),
                victim.Poisons.StacksAtDeath(now))
            {
                Ignited = victim.Ignites.Burning || victim.Ignites.DiedBurning || victim.Ignites.IgnitedAt(now),
                Chilled = victim.ChilledAtDeath ?? victim.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                Shocked = victim.ShockedAtDeath ?? victim.Ailments.ShockedAtDeath(now),
                Cursed = victim.CursedAtDeath,
                WitherStacks = victim.WitherStacksAtDeath,
                Taunted = victim.TauntedAtDeath || victim.TauntedUntil > now,
            };
            ApplyMinionItemCharges(player, fighter, killed, MinionWeaponProfile(player, fighter), now, AreaRng(player));
        }
        if (fighter.Definition.Kind == "AnimatedGuardian")
        {
            ApplyGuardianDeathsOathLocked(player, fighter, now);
            int legacyChance = fighter.Monster.Effects[Stat.ScorchedEnemiesExplodeOnDeathFor8PctLifeAsFireDegenChance];
            if (legacyChance > 0) TryTriggerLegacyOfFuryBurnLocked(player, victim, legacyChance, now);
        }
        if (fighter.Definition.Kind == "RagingSpirit" && (victim.Ignites.DiedBurning || victim.Ignites.IgnitedAt(now))
            && PlayerStatValues(player).GetValueOrDefault(Stat.RagingSpiritsRefreshDurationWhenTheyKillIgnitedEnemy) != 0
            && player.Summons.Definitions.TryGetValue(fighter.Id, out var spirit) && spirit.Family == "RagingSpirit")
            RefreshSummonDuration(player, fighter, spirit, now);
        MinionOnslaughtOnKillLocked(player, fighter, now);
        MinionUnholyMightOnKillLocked(player, fighter, now);
        RecoverMinionOnKillLocked(player, fighter, victim, now);
        var effects = fighter.Monster.Effects;
        if ((effects[Stat.MinimumAddedLightningDamagePerShockedEnemyKilledRecently] != 0
                || effects[Stat.MaximumAddedLightningDamagePerShockedEnemyKilledRecently] != 0)
            && (victim.ShockedAtDeath == true || victim.Ailments.ShockedAtDeath(now)))
            (fighter.RecentShockedKills ??= []).Enqueue(now);
        if (effects[Stat.EnemyShockOnKill] != 0 && !victim.Ailments.Shattered && !victim.CorpseConsumed)
        {
            int Get(uint stat) => effects[stat];
            victim.Ailments.ShockOnKill(now, Get, name => victim.Effects[name],
                AilmentArea(Get, _ => 0, spell: false), MonsterShockRules(Get));
        }
        MinionGrantsNearbyChargesOnKillLocked(player, fighter, now);
        QueueGuardianWeaponOnKillLocked(player, fighter, at, now);
    }

    static long MinionLifeOnKill(Player player, GolemState.Golem fighter, SpawnedMonster victim, double now)
    {
        var body = fighter.Monster;
        var effects = body.Effects;
        long flat = effects[Stat.BaseLifeGainedOnEnemyDeath] + (long)effects[Stat.LifeGainedOnEnemyDeathPerLevel] * body.Level;
        long pct = effects[Stat.RecoverPctMaximumLifeOnKill];
        if (victim.Ignites.DiedBurning || victim.Ignites.IgnitedAt(now))
            flat += effects[Stat.LifeGainedOnKillingIgnitedEnemies];
        if (victim.ChilledAtDeath ?? victim.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            pct += effects[Stat.RecoverPctMaximumLifeOnKillingChilledEnemy];
        if (victim.CursedAtDeath) pct += effects[Stat.RecoverPctMaximumLifeOnKillingCursedEnemy];
        pct += (long)victim.WitherStacksAtDeath * effects[Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct];
        long poisoned = (long)GolemStat(fighter.Player, Stat.MinionsRecoverPctMaximumLifeOnKillingPoisonedEnemy)
            + effects[Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy];
        int perPoison = effects[Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill];
        int stacks = poisoned != 0 || perPoison != 0 ? victim.Poisons.StacksAtDeath(now) : 0;
        if (stacks > 0) pct += poisoned;
        if (effects[Stat.RecoverMaximumLifeOnEnemyKilledChancePct] is > 0 and var chance
            && GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player)))
            pct = Math.Max(100, pct);
        double amount = flat + body.MaxLife * (pct * 100d + stacks * (double)perPoison) / 10000;
        return amount > 0 ? (long)Math.Min(body.MaxLife, amount) : 0;
    }

    static void RecoverMinionOnKillLocked(Player player, GolemState.Golem fighter, SpawnedMonster victim, double now)
    {
        var body = fighter.Monster;
        if (body.Dead || body.Life == 0 || !GolemCurrent(player, fighter)) return;
        var effects = body.Effects;
        if (body.Life < body.MaxLife && effects[Stat.CannotRecoverLife] == 0 && effects[Stat.KeystoneVaalPact] == 0)
        {
            RecoverMinionLifeLocked(player, fighter, MinionLifeOnKill(player, fighter, victim, now));
        }

        if (fighter.ShieldPool.Full || fighter.MaximumShield == 0
            || effects[Stat.CannotRecoverEnergyShield] != 0 || effects[Stat.NoEnergyShieldRecovery] != 0) return;
        long shield = effects[Stat.BaseEnergyShieldGainedOnEnemyDeath] + (long)effects[Stat.EnergyShieldGainedOnEnemyDeathPerLevel] * body.Level;
        if (victim.ShockedAtDeath ?? victim.Ailments.ShockedAtDeath(now)) shield += effects[Stat.GainXEnergyShieldOnKillingShockedEnemy];
        long shieldPct = effects[Stat.RecoverEnergyShieldPctOnKill];
        if (victim.CursedAtDeath) shieldPct += effects[Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy];
        double gain = shield + fighter.MaximumShield * (double)shieldPct / 100;
        RecoverMinionShieldLocked(player, fighter, gain, now);
    }

    static void RecoverMinionShieldLocked(Player player, GolemState.Golem fighter, double gain, double now)
    {
        var body = fighter.Monster;
        if (gain < 1 || fighter.ShieldPool.Full || fighter.MaximumShield == 0 || body.Dead || body.Life == 0
            || body.Effects[Stat.CannotRecoverEnergyShield] != 0 || body.Effects[Stat.NoEnergyShieldRecovery] != 0) return;
        fighter.ShieldPool.Recover((uint)Math.Min(fighter.MaximumShield, gain),
            MonsterRecoveryCeiling(body, fighter.Shield, fighter.MaximumShield));
        if (fighter.ShieldPool.Full && MinionShieldLeeches.TryGetValue(fighter, out var leech))
            TrimFullMinionShieldLeech(fighter, leech, now);
        PublishEnergyShieldLocked(player, fighter);
    }

    static void RecoverMinionLifeLocked(Player player, GolemState.Golem fighter, long life)
    {
        var body = fighter.Monster;
        if (life <= 0 || body.Dead || body.Life == 0 || body.Life >= body.MaxLife || !GolemCurrent(player, fighter)
            || LifeRecovery.NonLeechBlocked(key => body.Effects[key])) return;
        uint ceiling = MonsterRecoveryCeiling(body, body.Life, body.MaxLife);
        if (body.Life >= ceiling) return;
        body.Life = (uint)Math.Min(ceiling, body.Life + life);
        if (body.Life == body.MaxLife) ClearMinionLifeLeechOnFullLocked(player, fighter, AreaTime(player));
        player.Minions.OutputQueue.Add(new([], null, fighter.Id, body, PlayerMinions.OutputKind.Life));
    }

    static void MinionOnslaughtOnKillLocked(Player player, GolemState.Golem fighter, double now)
    {
        int chance = fighter.Monster.Effects[Stat.ChanceToGainOnslaughtOnKillFor4SecondsPct];
        if (chance <= 0 || fighter.Monster.Dead || !GolemCurrent(player, fighter)
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        GainMinionOnslaughtLocked(player, fighter, now, 4);
    }

    static void GainMinionOnslaughtLocked(Player player, GolemState.Golem fighter, double now, double seconds)
    {
        if (fighter.OnslaughtUntil >= now + seconds) return;
        fighter.OnslaughtUntil = now + seconds;
        if (ItemsFor(player).Onslaught is { } onslaught)
            player.Area.Buffs.Set(fighter.Id, new(onslaught.BuffRow, fighter.Id, U68: Buff.Seconds(seconds)));
    }

    static void MinionUnholyMightOnKillLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (fighter.Monster.Dead || fighter.Monster.Life == 0 || !GolemCurrent(player, fighter)) return;
        double seconds = MinionKillUnholyMightSeconds(fighter.Monster.Effects, AreaRng(player));
        if (seconds > 0) GrantMinionUnholyMight(fighter, now + seconds);
    }

    static double MinionKillUnholyMightSeconds(MonsterModEffects effects, Random random)
    {
        double seconds = Math.Max(0, effects[Stat.UnholyMightOnKillDurationMs]) / 1000d;
        int chance = effects[Stat.ChanceToGainUnholyMightOnKillFor4SecondsPct];
        if (chance > 0 && RandomRolls.Chance(chance, 100, random)) seconds = Math.Max(seconds, 4);
        return seconds;
    }

    static void MinionUnholyMightOnSpellHitLocked(Player player, GolemState.Golem fighter, bool spell, int chance, double now)
    {
        if (spell) TryGrantMinionUnholyMightLocked(player, fighter, chance, now);
    }

    static void TryGrantMinionUnholyMightLocked(Player player, GolemState.Golem fighter, int chance, double now)
    {
        if (chance <= 0 || fighter.Monster.Dead || !GolemCurrent(player, fighter)
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        GrantMinionUnholyMight(fighter, now + 4);
    }

    static void GrantMinionUnholyMight(GolemState.Golem fighter, double until)
    {
        if (fighter.UnholyMightUntil >= until) return;
        fighter.UnholyMightUntil = until;
        fighter.InputHash = 0;
    }

    static void CommitAcceptedHitLocked(Player player, uint id, SpawnedMonster monster, MonsterHit hit, int damage,
        double now, string by, bool playerKill, bool deferKill = false, StunHit? stun = null, bool damageOverTime = false,
        IReadOnlyDictionary<uint, int>? skill = null, int extraKillIiq = 0, int extraKillIir = 0, uint killerId = 0, bool destroyCorpse = false)
    {
        var state = player.Minions;
        if (hit.Life == 0)
        {
            if (skill is not null) KillLootSupport.Read(skill).Record(monster);
            if (extraKillIiq > 0)
                monster.KilledWithItemQuantityPct = ActorScale.Saturate((long)monster.KilledWithItemQuantityPct + extraKillIiq);
            if (extraKillIir > 0)
                monster.KilledWithItemRarityPct = ActorScale.Saturate((long)monster.KilledWithItemRarityPct + extraKillIir);
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        }
        if (!damageOverTime && HitReaction.TryFlinch(monster, stun ?? new(damage), now, AreaRng(player)))
            state.OutputQueue.Add(new([], $"0x01d1 monster 0x{id:x} TakeHit recovery", id, monster,
                PlayerMinions.OutputKind.Flinch, monster.FlinchUntil, monster.ActionGeneration));
        state.OutputQueue.Add(new([], $"0x01b1 monster 0x{id:x} hit by {by} for {damage}, life {hit.Life}/{monster.MaxLife}{(hit.Life == 0 ? " (dies)" : "")}",
            id, monster, PlayerMinions.OutputKind.Life));
        if (hit.Life == 0 && !deferKill) CommitAcceptedKillLocked(player, id, monster, now, playerKill, chargeBatch: null, killerId: killerId, destroyCorpse: destroyCorpse, skill: playerKill && !damageOverTime ? skill : null);
    }

    public static void CommitAcceptedKillLocked(Player player, uint victimId, SpawnedMonster monster, double now, bool playerKill, List<PlayerMinions.AcceptedCharges>? chargeBatch = null) =>
        CommitAcceptedKillLocked(player, victimId, monster, now, playerKill, chargeBatch, killerId: 0);

    // Queues what a kill's quest flag change publishes on the player's minion state: the flag record and the room
    // releases as outputs, the rest (PublishQuestFlagsAfterRecord, which also sends the stats a quest flag changes)
    // for PublishMinionOutcomesFor to run under QuestGate once the record is sent. The queues live on the player, not
    // in a module or a projectile session, so a module reload or an area change that starts and then fails does not
    // lose them. Minion and projectile kills use it; a direct hit publishes at once (SetQuestFlags).
    internal static void QueueKillQuestFlagsLocked(Player player, QuestFlagCommit quest)
    {
        foreach (string flag in quest.Changed)
            Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}: quest flag {flag} set");
        if (player.Closed || !player.Connection.PlayerSent) return;
        var state = player.Minions;
        state.OutputQueue.Add(new([], "0x02bc player quest flags (accepted kill)",
            Kind: PlayerMinions.OutputKind.QuestFlags));
        foreach (uint id in quest.Removed)
        {
            // Pin the original create across deferred publication. Predictive creates may be unframed.
            var target = player.Connection.WorldOutput.ActiveObject(id,
                allowUntracked: !player.Connection.LockstepClient);
            if (target is null) continue;
            state.OutputQueue.Add(new PlayerMinions.QuestRoomRelease(id, quest.RemovedFlags?.GetValueOrDefault(id))
            {
                Incarnation = target,
            });
        }
        state.PendingKillQuestFlags.Enqueue(([.. quest.Changed], [.. quest.Effective]));
    }

    internal static void CommitAcceptedKillLocked(Player player, uint victimId, SpawnedMonster monster, double now, bool playerKill, List<PlayerMinions.AcceptedCharges>? chargeBatch, uint killerId, bool destroyCorpse = false, IReadOnlyDictionary<uint, int>? skill = null)
    {
        var recipients = GameEvents.TakeKillRecipients(player, monster);
        playerKill = CountsAsPlayerKill(player, monster, playerKill);
        SetStats(player, victimId, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        monster.RecordRitualTributeAtDeath(player, now);
        if (monster.ShockedAtDeath is null) CaptureLootAilmentsAtDeath(monster, now);
        SpreadPestilentStrike(player, victimId, monster, now);
        if (SpreadContagionLocked(player, victimId, monster, now) is { } contagion && player.Connection.PlayerSent)
            player.KillShares.Enqueue(_ => ShowContagionSpread(player, contagion.At, contagion.Radius, contagion.Ao));
        RememberCursedCorpse(player, victimId, monster);
        QueueInfernalBlowDeath(monster, now);
        QueueInfernalCryDeath(victimId, monster, now);
        QueueVoltaxicBurstDeath(victimId, monster, now);
        TransferCursesOnDeathLocked(player, monster, now);
        HitSummonsOnDeathLocked(player, victimId, monster, now);
        QueueEssenceDeathSpawnLocked(player, victimId, monster);
        var state = player.Minions;
        QueueVaalSoulPresentationLocked(player, "Vaal souls after minion kill");
        var at = monster.Walk.Position(now);
        QueueDeathBurst(player, victimId, monster, at);
        if (!state.Rewarded.Add(monster) || HardcoreProgressBlocked(player) || monster.Variety is not { } variety || !monster.Hostile) return;
        bool corpseDestroyed = destroyCorpse && !monster.Ailments.Shattered && DestroyHitKillCorpseLocked(player, victimId, monster);
        if (corpseDestroyed)
        {
            // Same as the projectile site: re-select a viewer still in the area (#2771).
            var corpseArea = player.Area;
            var corpseInstance = player.Instance;
            StartPastDeparture(async () =>
            {
                if (!CurrentGameRules) return;
                bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, corpseArea);
                if (DeathBursts.Actor(player, corpseInstance?.PlayersExcept(player.Id) ?? [], Here) is { } artActor)
                    await SendDestroyedCorpseArt(artActor, at);
                await RemoveThroughPlayersHere(player, corpseArea, corpseInstance, victimId,
                    $"0x02bd corpse 0x{victimId:x} destroyed on mercenary hit kill");
            });
        }
        bool creditedByGravebind = !playerKill && GravebindCreditsKill(player, at, now);
        if (playerKill) RecordVaalDeathFortification(player, monster);
        playerKill |= creditedByGravebind;
        var gravebindRecipient = GravebindPartyRecipient(player, victimId, at, now);
        uint slayer = killerId != 0 ? killerId : playerKill ? player.Id : 0;
        if (!KingInMists.IsFetish(variety) && TryBuildActorOnKill(player, victimId, monster, player.Id, slayer,
                KillOrder(player, slayer != 0 ? slayer : player.Id), out var effects) is { } onKill)
        {
            state.OutputQueue.Add(new(onKill, null, WorldId: player.Id));
            if (effects != null)
                foreach (var effect in effects) state.OutputQueue.Add(new(effect, null, WorldId: player.Id));
        }
        var partyShares = PartyExperienceShares(player, at);
        var modMonster = DescribeMonster(monster, at, recipients);
        ShareKillCore(player, victimId, monster, variety, at, partyShares, now, gravebindRecipient,
            player.Instance.World.MonsterOrigins.ContainsKey(victimId), modMonster);
        // A shattered kill leaves no corpse: it goes with its burst (Shatter.cs). After ShareKill, which looks it up.
        if (ShatterCorpseLocked(player, victimId, monster))
        {
            var (area, instance, epoch) = (player.Area, player.Instance, player.ProjectileEpoch);
            StartPastDeparture(() => SendShatter(player, victimId, monster, at, area, instance, epoch));
        }
        SoulEaterSoul(player, victimId, at);
        MinionSoulEaterSoulLocked(player, monster, at, now);
        MonsterKits.GrantKinDeathChargesLocked(player.Area, victimId, monster, now, player);
        // Also for a destroyed corpse: ExecuteDeathSkills then leaves only the caustic cloud and the tar.
        ProjectilesFor(player).EnqueueLater(() => MonsterKits.ExecuteDeathSkills(player, victimId, monster, at));
        var killer = PlayerOf(player);
        // An admitted player kill retains its mod notification and charge event; owned kills do not acquire either.
        if (playerKill) QueueMadnessExplosionLocked(player, victimId, monster);
        if (playerKill && gravebindRecipient is null)
        {
            WitchbaneOnKill(player, monster, now);
            RecordPlayerMonsterKill(player, monster, now);
            SpiritChargeOnKill(player, now);
            state.OutputQueue.Add(new([], null, Kind: PlayerMinions.OutputKind.PlayerKill, Kill: modMonster));
            var charge = new PlayerMinions.AcceptedCharges(true, false, monster.Rarity, null, null, false, now,
                Frozen: monster.Ailments.FrozenAtDeath(now), Poisons: monster.Poisons.StacksAtDeath(now))
            {
                Monster = monster,
                Ignited = monster.Ignites.Burning || monster.Ignites.DiedBurning,
                Chilled = monster.ChilledAtDeath
                    ?? monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                Shocked = monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(now),
                Cursed = monster.CursedAtDeath,
                WitherStacks = monster.WitherStacksAtDeath,
                Taunted = monster.TauntedAtDeath || monster.TauntedUntil > now,
            };
            ChargeEvent.Kill? killEvent = null;
            if (chargeBatch is not null) chargeBatch.Add(charge);
            else killEvent = CommitAcceptedChargeBatchLocked(player, [charge], CharacterPlayerStats(player), afterKillRecovery: false);
            if (monster.TauntedAtDeath) RecordTauntedKillLocked(player, now);
            if (OnslaughtOnKill(player, now, monster.TauntedAtDeath, monster))
                ProjectilesFor(player).EnqueueLater(() => SendKillOnslaught(player));
            GainChaoticMightOnKill(player, now);
            if (GrantKillBuffsLocked(player, monster, meleeKill: false, now, AreaRng(player)))
                ProjectilesFor(player).EnqueueLater(() => SendWardBreak(player));
            if (TryRollJewelRound5PunishmentOnKill(player, PlayerStatValues(player), now, AreaRng(player), out var punishment))
                ProjectilesFor(player).EnqueueLater(() => AddPlayerDebuff(player, punishment.Buff, player.Id, punishment.Stats, punishment.BaseSeconds, endsOnDeath: true));
            if (RecoverOnKill(player, monster, tincture: null) is int deathEpoch)
                ProjectilesFor(player).EnqueueLater(() => PlayerDiedAtEpoch(player,
                    "death from life lost on kill", deathEpoch, cause: DeathCause.LifeLostOnKill));
            else if (killEvent is not null && player.PlayerLife > 0)
                GainAfterKillRecovery(player, killEvent);
            SelfBuffsOnKill(player);
            QueueEquipmentKillTriggersLocked(player, monster, at);
            var explosionEquipment = CaptureKillEquipment(player, monster, at, now);
            SporeguardOnKillLocked(player, at, now);
            ProjectilesFor(player).EnqueueLater(async () => await ExplodeOnKill(player, victimId, monster, at, explosionEquipment, skill));
        }
        else if (gravebindRecipient is null && IsTotemKill(monster)
            && PlayerStatValues(player).GetValueOrDefault(Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance) > 0)
            ProjectilesFor(player).EnqueueLater(async () => await ExplodeOnKill(player, victimId, monster, at, totemOnly: true));
        var packets = new List<(byte[] Packet, string? Log)>();
        bool firstBossKill = AnyFirstKill(player, variety.Id);
        if (CommitQuestFlags(player, QuestFlagsOnKill(player, variety.Id)) is { } quest)
            QueueKillQuestFlagsLocked(player, quest);
        var kill = new KillContext(player, monster, variety.Id, at)
        {
            PlayerKill = playerKill, CreditedByGravebind = creditedByGravebind, CommittedOutput = packets,
            RecipientsAtDeath = recipients,
        };
        if (gravebindRecipient is null)
            foreach (var run in GameEvents.Kill.For(player)) run(kill);
        foreach (var (packet, log) in packets) state.OutputQueue.Add(new(packet, log));
        if (kill.Afterwards.Count > 0)
        {
            var afterwards = MinionKillAfterwards.GetOrCreateValue(player);
            foreach (var send in kill.Afterwards) afterwards.Enqueue(send);
        }
        uint xp = 0, gemXp = 0;
        if (!MonsterGivesNoRewards(monster) && player.PlayerLife > 0 && Dist(at, player.Walk.Position(now)) <= ExperienceRange)
            (xp, gemXp) = ComputeKillExperience(player, monster, variety, modMonster, PartyExperienceShareOf(partyShares, player));
        var gemRows = new List<(byte Row, uint[] Items)>();
        // Stamped before the commit: a resend or socket change that can already see this kill's experience moves it.
        long gemLayout = ItemsOf(player).GemLayout;
        var (gemPackets, leveled) = CommitGemExperience(player, gemXp, gemRows);
        if (gemRows.Count > 0)
            state.OutputQueue.Add(new(gemPackets.SingleOrDefault() ?? [], "gem experience", Kind: PlayerMinions.OutputKind.GemInventory,
                GemRows: gemRows, GemLayout: gemLayout));
        if (leveled) state.StatRevision++;
        // The level rule's experience is a kill reward like the one above, under the same liveness guard: a dead character
        // that levelled here would be refilled below and Resurrect (which refuses while PlayerLife > 0) would never run.
        if (player.PlayerLife > 0 && QuestsOf(player).LevelAfterKill(player.Layout.Id, variety.Id) is int required and > 1
            && required <= CharacterStats.LevelStarts.Count)
            xp = (uint)Math.Max(xp, Math.Max(0L, (long)CharacterStats.LevelStarts[required - 1] - player.Character.Experience));
        if (xp > 0 && RecordExperienceGain(player, xp) is { } change)
        {
            state.OutputQueue.Add(new([], $"0x02bc current player experience ({monster.Rarity} {monster.Label} 0x{victimId:x})", Kind: PlayerMinions.OutputKind.Experience));
            int level = Progression.LevelFor(change.After, CharacterStats.LevelStarts);
            if (level != player.Pools.Level)
            {
                int before = CommitExperienceLevel(player, level);
                state.PendingLevelBefore ??= before;
                player.PlayerLife = LifeCap(player); player.PlayerMana = (uint)UnreservedMana(player);
                RefillPlayerEnergyShield(player); TrimLeechLocked(player);
                state.StatRevision++; state.AccountRevision++;
                state.OutputQueue.Add(new([], "0x0033 current passive skill tree (accepted level)", Kind: PlayerMinions.OutputKind.Passives));
            }
        }
        int speciesFlaskPct = SpeciesFlaskChargesPct(player, monster);
        if (MonsterGrantsKillFlaskCharges(monster, speciesFlaskPct))
            state.FlaskRewards.Add(new(monster.Rarity)
            {
                SpeciesPct = speciesFlaskPct,
                KillChargesPct = BleedingKillFlaskChargesPct(player, monster.BleedSourcesAtDeath?.Contains(player.Id) == true),
                KillGainIncrease = MarkedKillFlaskGain(player, monster),
            });
        var rng = AreaRng(player);
        bool animate = AnimateMapWeaponDrops(player, monster);
        var stacked = RollKillLoot(player, monster, at, rng, firstBossKill, award: true);
        if (stacked.Count == 0) return;
        foreach (var drop in stacked)
        {
            var (x, y) = ScatterDropPosition(player, at, rng);
            if (animate && drop.Type.Components.Contains("Weapon"))
            {
                var instance = player.Instance;
                MinionKillAfterwards.GetOrCreateValue(player).Enqueue(async () =>
                {
                    if (await MapStrongboxes.SpawnAnimatedReward(instance, player, drop, (x, y), monster.Level)) return;
                    var weapon = new WorldItemObject(x, y, drop.Item);
                    uint weaponId = instance.Ground.Add(weapon, player);
                    await SendGroundItem(player, weaponId, weapon, $"world item 0x{weaponId:x} {drop.Type.Name}", justDropped: true);
                });
                continue;
            }
            var ground = new WorldItemObject(x, y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            if (id == 0) continue;
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            state.OutputQueue.Add(new([], $"world item 0x{id:x} {name} dropped by {monster.Label} at ({x}, {y})",
                TargetId: id, Kind: PlayerMinions.OutputKind.GroundItem));
        }
    }

    // Only the existing current minion role/caller drains. Selection, validation and consumption share the real send gate.
    public static Task PublishMinionOutcomes(Player player) =>
        PublishMinionOutcomesFor(player, CombatLifetime);

    // Most map kills leave the overlay at "more than 50". Prove that with a prefix of the live table.
    // A party member may still need the count, and Thorough Exploration needs the exact total.
    static bool RemainingAlreadyCapped(Player player, ref List<SpawnedMonster>? witnesses)
    {
        const int cap = InstanceProtocol.MonstersRemainingMoreThan50;
        if (player.SentMonstersRemaining != cap || player.Area.Monsters.Count < cap
            || player.Instance?.Presence.PlayersExcept(player.Id).Length > 0
            || MapModsOf(player)?.Get(Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain) > 0) return false;
        // A kill hook can change the population without replacing the table. Recheck the actual
        // survivors before skipping a count, including their binding in case the hook removed them.
        if (witnesses is { Count: cap })
        {
            int i = 0;
            while (i < cap && ReferenceEquals(witnesses[i].ActiveArea, player.Area) && MonsterLiving(witnesses[i])) i++;
            if (i == cap) return true;
        }
        (witnesses ??= new(cap)).Clear();
        foreach (var monster in player.Area.Monsters.Values)
        {
            if (!MonsterLiving(monster)) continue;
            witnesses.Add(monster);
            if (witnesses.Count == cap) return true;
        }
        return false;
    }

    static void DrainOutputPrefix(List<PlayerMinions.Output> queue, int consumed)
    {
        if (consumed <= 0) return;
        if (consumed >= queue.Count) queue.Clear();
        else queue.RemoveRange(0, consumed);
    }

    static bool IsBatchableWorldOutput(PlayerMinions.Output output, out uint worldId)
    {
        worldId = 0;
        if (output.CreatesObject || output.RemovesObject || output.Private) return false;
        switch (output.Kind)
        {
            case PlayerMinions.OutputKind.Packet:
            case PlayerMinions.OutputKind.Life:
            case PlayerMinions.OutputKind.Flinch:
            case PlayerMinions.OutputKind.GolemAction:
            case PlayerMinions.OutputKind.GolemIncoming:
            case PlayerMinions.OutputKind.EnergyShield:
                break;
            default:
                return false;
        }
        uint? id = output.WorldId ?? (output.Kind switch
        {
            PlayerMinions.OutputKind.Life or PlayerMinions.OutputKind.Flinch
                or PlayerMinions.OutputKind.GolemIncoming or PlayerMinions.OutputKind.GolemAction
                or PlayerMinions.OutputKind.EnergyShield => output.TargetId,
            _ => null,
        });
        if (id is not uint resolved) return false;
        worldId = resolved;
        return true;
    }

    static bool IsQueuedMoveOrder(PlayerMinions.Output output) =>
        output.Kind == PlayerMinions.OutputKind.Packet && output.Packet.Length == 0
        && output.At is not null && output.TeleportGroundZ is null
        && output.Target is not null && output.TargetId is not null;

    static byte[]? ProjectMinionOutput(Player player, PlayerMinions.Output output, out byte[][]? actionRecords,
        List<(GolemState.Golem Golem, PublishedMinionSkillSignature? Signature)>? pendingSkillSignatures = null)
    {
        actionRecords = null;
        if (output.RemovesObject)
            return InstanceProtocol.RemoveObject(output.WorldId!.Value);
        if (output.Kind == PlayerMinions.OutputKind.Remove)
            return output.TargetId is uint gone && !player.Area.Monsters.ContainsKey(gone) ? output.Packet : null;
        if (output.Kind == PlayerMinions.OutputKind.MonsterType)
        {
            var type = output.MonsterType!.Value;
            bool added;
            lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((type.Row, type.Level));
            if (added) player.Connection.SentMonsterTypes.TryAdd(type, 0);
            return added ? InstanceEntities.MonsterTypes([type], preload: 0) : null;
        }
        if (output.Kind == PlayerMinions.OutputKind.QuestFlags) return QuestFlagPresentation(player);
        if (output.Kind == PlayerMinions.OutputKind.QuestTransition)
            return []; // The declared transition records are built in the same admission below.
        if (output.Kind == PlayerMinions.OutputKind.Passives) return PassivesMessage(player).Bytes;
        if (output.Kind == PlayerMinions.OutputKind.GemInventory)
        {
            // The kill's S→C 0x00c3, the same as a direct kill's; or the earning hosts as they are now (0x00bf).
            if (output.Packet.Length > 0
                && CommittedGemExperienceStillLands(player, output.GemLayout)) return output.Packet;
            var items = ItemsOf(player);
            items.GemRowsResent();
            return [.. output.GemRows!.SelectMany(gems =>
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(gems.Row),
                items.NextRevision(gems.Row), gems.Items,
                [.. items.Items(gems.Row).Where(item => gems.Items.Contains(item.Id)).Select(item =>
                    EnergyBladeItem(player, gems.Row, item))]))];
        }
        if (output.Kind == PlayerMinions.OutputKind.Charges) return AcceptedChargePresentationLocked(player,
            player.Connection.Remote);
        if (output.Kind == PlayerMinions.OutputKind.RighteousFireRing)
            return RighteousFireRingCurrentLocked(player, output.RighteousFireRing!) ? output.Packet : null;
        if (output.Target is not null && output.TargetId is uint id
            && !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), output.Target)) return null;
        if (output.Kind == PlayerMinions.OutputKind.GolemAction)
        {
            actionRecords = GolemActionRecords(player, output, pendingSkillSignatures);
            return actionRecords is null ? null : [.. actionRecords.SelectMany(p => p)];
        }
        if (output.Kind == PlayerMinions.OutputKind.GolemIncoming) return GolemIncomingPresentation(player, output);
        if (output.Kind == PlayerMinions.OutputKind.EnergyShield)
        {
            actionRecords = GolemEnergyShieldRecords(player, output);
            return actionRecords is null ? null : [.. actionRecords.SelectMany(p => p)];
        }
        if (output.Action != 0 && output.Target?.ActionGeneration != output.Action) return null;
        return output.Kind switch
        {
            PlayerMinions.OutputKind.Life => output.Target!.Life == 0
                && output.DeathKind != InstanceProtocol.DeathKindNormal
                ? InstanceProtocol.LifeUpdate(output.TargetId!.Value, 0, u2c: output.DeathKind) : [],
            PlayerMinions.OutputKind.Vaal => VaalSoulPresentation(player),
            PlayerMinions.OutputKind.Experience =>
                InstanceEntities.PlayerExperienceUpdate(player.Id, CurrentExperience(player)),
            PlayerMinions.OutputKind.Flinch => output.Target is { Dead: false } m && m.ActionGeneration == output.Action
                && output.Until > AreaTime(player) ? TakeHitPacket(player, output.TargetId!.Value, m, output.Until,
                    AreaTime(player)) : null,
            PlayerMinions.OutputKind.Packet when output.TargetId is uint teleportId
                && output.Target is { } teleportMonster
                && output.At is { } teleportAt && output.TeleportGroundZ is float groundZ
                => MonsterPositionCorrection(teleportId, teleportMonster, teleportAt, groundZ: groundZ),
            PlayerMinions.OutputKind.Packet when output.Packet.Length == 0 && output.At is { } moveTo
                && output.Target is { } mover && output.TargetId is uint moverId
                => GolemMoveAtGate(player, moverId, mover, moveTo, output.Action),
            _ => output.Packet,
        };
    }

    static async Task PublishMinionOutcomesFor(Player player,
        IModuleLifetime? rules)
    {
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules);
        if (Current()) await RunMinionDeathHits(player);
        var state = player.Minions;
        List<SpawnedMonster>? survivors = null;
        PlayerMinions.Output? previous = null;
        List<(PlayerMinions.Output Output, uint WorldId)>? batch = null;
        Dictionary<uint, WorldObject>? targetMap = null;
        List<WorldObject>? requires = null;
        List<OutputRecord>? records = null;
        List<(GolemState.Golem Golem, PublishedMinionSkillSignature? Signature)>? pendingSkillSignatures = null;
        while (true)
        {
            if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0) break;
            var output = state.OutputQueue[0];
            // Admission can reject a send before its projection runs. Leave the head for a later drain.
            if (ReferenceEquals(previous, output) || player.Connection.WorldOutput.Closed) return;
            previous = output;
            if ((player.Connection.LockstepClient || InAreaFrame(player))
                && state.OutputQueue.Count > 1
                && IsBatchableWorldOutput(output, out uint firstWorldId))
            {
                (batch ??= []).Clear();
                batch.Add((output, firstWorldId));
                int maxBatch = Math.Min(state.OutputQueue.Count, 64);
                for (int i = 1; i < maxBatch; i++)
                {
                    var candidate = state.OutputQueue[i];
                    if (!IsBatchableWorldOutput(candidate, out uint nextWorldId)) break;
                    batch.Add((candidate, nextWorldId));
                }
                if (batch.Count > 1)
                {
                    var worldOutput = player.Connection.WorldOutput;
                    (targetMap ??= new(batch.Count)).Clear();
                    (requires ??= new(batch.Count)).Clear();
                    for (int i = 0; i < batch.Count; i++)
                    {
                        uint wid = batch[i].WorldId;
                        if (!targetMap.ContainsKey(wid))
                        {
                            var obj = worldOutput.PublishedObject(wid);
                            targetMap[wid] = obj;
                            requires.Add(obj);
                        }
                    }
                    bool admitted = await SendWorldBatch(player, requires, _ =>
                    {
                        if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                            || !ReferenceEquals(state.OutputQueue[0], batch[0].Output)) return null;
                        bool walkersSteppedForMoves = false;
                        IDisposable? planning = null;
                        (records ??= new(batch.Count)).Clear();
                        (pendingSkillSignatures ??= []).Clear();
                        int head = 0;
                        bool projecting = false;
                        try
                        {
                            while (head < batch.Count && head < state.OutputQueue.Count
                                && ReferenceEquals(state.OutputQueue[head], batch[head].Output))
                            {
                                var (item, wid) = batch[head];
                                if (!walkersSteppedForMoves && IsQueuedMoveOrder(item))
                                {
                                    walkersSteppedForMoves = true;
                                    double planningNow = AreaTime(player);
                                    if (player.Connection.LockstepClient
                                        && player.Connection.LockstepFrame is { } moveFrame)
                                    {
                                        StepWalkers(player, moveFrame.Start);
                                        planningNow = moveFrame.Start;
                                    }
                                    planning = player.BeginPlanningBlockers(planningNow);
                                }
                                var targetObj = targetMap[wid];
                                projecting = true;
                                byte[]? bytes = ProjectMinionOutput(player, item, out var multi,
                                    pendingSkillSignatures);
                                head++;
                                projecting = false;
                                int recordsBefore = records.Count;
                                if (multi is not null)
                                {
                                    for (int ri = 0; ri < multi.Length; ri++)
                                        if (multi[ri].Length > 0)
                                            records.Add(PresentedRecord(targetObj, multi[ri], item.Log));
                                }
                                else if (bytes is { Length: > 0 })
                                {
                                    records.Add(PresentedRecord(targetObj, bytes, item.Log));
                                }
                                if (item.InvalidatesSkillSignature is GolemState.Golem invalidated
                                    && records.Count > recordsBefore)
                                {
                                    pendingSkillSignatures.Add((invalidated, null));
                                }
                            }
                        }
                        catch
                        {
                            // Drain items already mutated before the throw plus the throwing projection (never
                            // unexecuted head+1).
                            int failedHead = projecting && head < batch.Count && head < state.OutputQueue.Count
                                && ReferenceEquals(state.OutputQueue[head], batch[head].Output) ? head + 1 : head;
                            DrainOutputPrefix(state.OutputQueue, failedHead);
                            pendingSkillSignatures?.Clear();
                            throw;
                        }
                        finally { planning?.Dispose(); }
                        DrainOutputPrefix(state.OutputQueue, head);
                        return new([.. records]);
                    });
                    if (admitted)
                    {
                        CommitMinionSkillSignatures(pendingSkillSignatures);
                        continue;
                    }
                    pendingSkillSignatures?.Clear();
                    if (state.OutputQueue.Count == 0 || !ReferenceEquals(state.OutputQueue[0], batch[0].Output))
                        continue;
                }
            }
            if (output.Kind == PlayerMinions.OutputKind.QuestKill)
            {
                if (player.Connection.LockstepClient)
                    await SendWorldBatch(player, [], admission =>
                    {
                        using var mutation = ProjectileMutation(player);
                        if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                            || !ReferenceEquals(state.OutputQueue[0], output)) return null;
                        var packets = CommitQuestKillOperation(player, output, admission);
                        DrainOutputPrefix(state.OutputQueue, 1);
                        return packets;
                    }, quest: true);
                else
                {
                    await player.Character.QuestGate.WaitAsync();
                    try
                    {
                        await Send(player, [], "accepted quest kill effects", atGate: () =>
                        {
                            using var mutation = ProjectileMutation(player);
                            if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                                || !ReferenceEquals(state.OutputQueue[0], output)) return null;
                            var admission = new WorldAdmission(player.Connection.WorldOutput, []);
                            var packets = CommitQuestKillOperation(player, output, admission);
                            admission.Finish(true);
                            DrainOutputPrefix(state.OutputQueue, 1);
                            return [.. packets.Records.SelectMany(r => r.CopyBytes())];
                        });
                    }
                    finally { player.Character.QuestGate.Release(); }
                }
                continue;
            }
            if (output.Kind == PlayerMinions.OutputKind.PlayerKill)
            {
                Task notification;
                if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                    || !ReferenceEquals(state.OutputQueue[0], output)) break;
                DrainOutputPrefix(state.OutputQueue, 1);
                // Start exactly once while claimed by the current owner. No Game callback is stored in the receipt.
                notification = GameEvents.RunMonsterKilled(new(player, output.Kill!));
                await notification;
                // A minion's kill is committed here, not through Game.MonsterKilled: the overlay's count (S→C 0x1a0) is one
                // monster smaller too.
                if (!RemainingAlreadyCapped(player, ref survivors)) await SendRemainingMonsters(player);
                continue;
            }
            if (output.Kind == PlayerMinions.OutputKind.GroundItem)
            {
                uint groundId = output.TargetId!.Value;
                await SendWorldCreate(player, groundId, () =>
                {
                    if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                        || !ReferenceEquals(state.OutputQueue[0], output)) return null;
                    DrainOutputPrefix(state.OutputQueue, 1);
                    return GroundItemPresentation(player, groundId, player.Instance.Ground.IsNewFor(player, groundId), includeWake: false);
                }, output.Log, wake: true);
                continue;
            }
            bool TryConsume()
            {
                if (!Current() || player.Closed || player.LeavingArea || state.OutputQueue.Count == 0
                    || !ReferenceEquals(state.OutputQueue[0], output)) return false;
                DrainOutputPrefix(state.OutputQueue, 1);
                return true;
            }
            if (output.Kind == PlayerMinions.OutputKind.QuestRoomRemove)
            {
                var release = output as PlayerMinions.QuestRoomRelease;
                await ReleaseQuestRoomObject(player, output.TargetId!.Value, release?.Flag,
                    TryConsume, release?.Incarnation);
                continue;
            }
            byte[][]? actionRecords = null;
            byte[]? Project()
            {
                if (!TryConsume()) return null;
                (pendingSkillSignatures ??= []).Clear();
                return ProjectMinionOutput(player, output, out actionRecords, pendingSkillSignatures);
            }
            uint? worldId = output.WorldId ?? (output.Kind switch
            {
                PlayerMinions.OutputKind.Life or PlayerMinions.OutputKind.Flinch or PlayerMinions.OutputKind.GolemIncoming => output.TargetId,
                PlayerMinions.OutputKind.Experience or PlayerMinions.OutputKind.Vaal or PlayerMinions.OutputKind.QuestFlags => player.Id,
                _ => null,
            });
            if (output.Kind == PlayerMinions.OutputKind.QuestTransition)
                await Private(player, () => SendWorldBatch(player, [], admission => Project() is null ? null
                    : QuestTransitionRecords(player, admission, output.TargetId!.Value, output.Transition!)));
            else if (output.CreatesObject)
            {
                // A quest item's ground object is this player's own view (CommitQuestItem, Output.Private): it must not
                // enter the area's shared record, or a later entrant is written another character's quest drop.
                if (output.Private) await Private(player, () => SendWorldCreate(player, output.WorldId!.Value, Project, output.Log));
                else await SendWorldCreate(player, output.WorldId!.Value, Project, output.Log);
            }
            else if (output.RemovesObject || output.Kind == PlayerMinions.OutputKind.Remove)
            {
                uint id = output.WorldId ?? output.TargetId!.Value;
                Task Remove() => SendWorldRemoval(player, id, output.Log, atGate: () =>
                {
                    var records = Project();
                    if (records is not null) player.UntrackProjectileObject(id);
                    return records;
                });
                if (output.Private) await Private(player, Remove);
                else await Remove();
            }
            else if (output.Kind is PlayerMinions.OutputKind.GolemAction or PlayerMinions.OutputKind.EnergyShield)
            {
                bool admitted = await SendWorldRecordsResult(player, output.TargetId!.Value,
                    () => Project() is null ? null : actionRecords, output.Log);
                if (admitted) CommitMinionSkillSignatures(pendingSkillSignatures);
                else pendingSkillSignatures?.Clear();
            }
            else if (output.InvalidatesSkillSignature is GolemState.Golem invalidated && worldId is uint invTargetId)
            {
                bool admitted = false;
                async Task SendInvalidating()
                {
                    admitted = await SendWorldRecordsResult(player, invTargetId,
                        () => Project() is { Length: > 0 } single ? [single] : null, output.Log);
                }
                if (output.Private) await Private(player, SendInvalidating);
                else await SendInvalidating();
                if (admitted) PublishedMinionSkillSignatures.Remove(invalidated);
            }
            else if (worldId is uint targetId)
            {
                if (output.Private) await Private(player, () => SendWorldRecord(player, targetId, [], output.Log, atGate: Project));
                else await SendWorldRecord(player, targetId, [], output.Log, atGate: Project);
            }
            else await Send(player, [], output.Log, atGate: Project);

        }
        // What committed kills left to do (the rest of their quest flags' publication, Game.Kill afterwards, animated
        // drops) belongs to the kills, not to the worker that published them. A superseded worker's
        // ProjectileOutputGuard would drop every send of an item it already took off the queue, so each item runs
        // without that guard (as StagedAttack.After does); only other rules, or the player closing or leaving the
        // area, stop the queue.
        var outputGuard = Program.ProjectileOutputGuard.Value;
        Program.ProjectileOutputGuard.Value = null;
        try
        {
            // The flags first, under QuestGate as SetQuestFlags publishes (the QuestKill output above takes the gate
            // too, so no caller of this method can hold it), and with an open row 534 talk's flags held back. A kill's
            // flags leave the queue only under the gate and only for these rules, as an output leaves OutputQueue:
            // after a module reload they wait for the first publish of the new rules. They also wait while a kill's
            // flag record is still in OutputQueue (a kill committed during this drain, or a worker that stopped
            // sending), so no kill's follow-up reaches the client before its record.
            while (CurrentGameRules && ReferenceEquals(CombatLifetime, rules) && !player.Closed && !player.LeavingArea
                && !state.PendingKillQuestFlags.IsEmpty)
            {
                await player.Character.QuestGate.WaitAsync();
                try
                {
                    if (!CurrentGameRules || !ReferenceEquals(CombatLifetime, rules) || player.Closed
                        || player.LeavingArea
                        || state.OutputQueue.Exists(output => output.Kind == PlayerMinions.OutputKind.QuestFlags)
                        || !state.PendingKillQuestFlags.TryDequeue(out var flags)) break;
                    if (player.Connection.PlayerSent)
                        await PublishQuestFlagsAfterRecord(player, flags.Changed, flags.Effective);
                }
                finally { player.Character.QuestGate.Release(); }
            }
            while (CurrentGameRules && ReferenceEquals(CombatLifetime, rules) && !player.Closed && !player.LeavingArea
                && MinionKillAfterwards.TryGetValue(player, out var afterwards)
                && afterwards.TryDequeue(out var send))
                await send();
        }
        finally { Program.ProjectileOutputGuard.Value = outputGuard; }
        while (true)
        {
            PlayerMinions.FlaskReward reward;
            if (!Current() || player.Closed || player.LeavingArea || state.FlaskRewards.Count == 0) break;
            if (HardcoreProgressBlocked(player)) { state.FlaskRewards.Clear(); break; }
            reward = state.FlaskRewards[0];
            await ChangeFlaskBar(player, items =>
            {
                if (player.Closed || player.LeavingArea || state.FlaskRewards.Count == 0 || !ReferenceEquals(state.FlaskRewards[0], reward)) return null;
                state.FlaskRewards.RemoveAt(0);
                var playerStats = CharacterPlayerStats(player);
                int Get(uint key) => playerStats.GetValueOrDefault(key);
                int areaIncrease = ActorScale.Saturate((long)MapFlaskChargeGain(player) + reward.KillGainIncrease);
                var changed = new List<InventoryItem>();
                List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local)>? fullCandidates = null;
                var flasks = Flasks.OrderedBar(items);
                for (int i = 0; i < flasks.Count; i++)
                {
                    var flask = flasks[i];
                    if (ItemsFor(player).ByHash(flask.Item.TypeHash) is not { } type
                        || ItemsFor(player).FlaskChargesOf(type) is not { } basis) continue;
                    var local = FlaskLocalStats(player, flask.Item);
                    var charges = FlaskCharges.Of(basis, local);
                    if (flask.Item.Charges >= charges.MaxCharges)
                    {
                        if (FlaskEnchantments.Matches(local, FlaskEnchantments.Trigger.Full, flask.X, flask.X,
                            active: false) && CanGainFlaskCharges(player, flask, local, playerStats))
                        {
                            double fullGain = reward.CritGains is { } cg ? cg.GetValueOrDefault(flask.Id)
                                : ScaledKillFlaskCharges(player, reward.Rarity, reward.KillChargesPct, playerStats,
                                    reward.SpeciesPct);
                            double fullScaled = fullGain * FlaskGainMultiplier(
                                player, flask.Id, local, Get, areaIncrease);
                            if (double.IsFinite(fullScaled) && fullScaled > 0)
                                (fullCandidates ??= []).Add((flask, local));
                        }
                        continue;
                    }
                    if (!CanGainFlaskCharges(player, flask, local, playerStats)) continue;
                    double gain = reward.CritGains is { } gains ? gains.GetValueOrDefault(flask.Id)
                        : ScaledKillFlaskCharges(player, reward.Rarity, reward.KillChargesPct, playerStats,
                            reward.SpeciesPct);
                    double scaled = gain * FlaskGainMultiplier(player, flask.Id, local, Get, areaIncrease);
                    if (!double.IsFinite(scaled) || scaled <= 0) continue;
                    int whole = player.FlaskChargeCarry.Take(flask.Id, scaled);
                    if (whole > 0 && items.ChangeUnsaved(
                        PlayerInventories.Flask, flask.Id, item => Flasks.Gain(item, charges, whole)) is { } done)
                        changed.Add(done);
                }
                return changed.Count == 0 && fullCandidates is null
                    ? null
                    : new FlaskBarChange(changed.Count == 0 ? [] : [.. changed.Select(i => i.Id)],
                        changed, fullCandidates, playerStats);
            }, _ => "0x00c6 flask charges (accepted minion kill)", retainOutput: true);
            if (!Current() || state.FlaskRewards.Count > 0 && ReferenceEquals(state.FlaskRewards[0], reward)) return;
        }
        long revision, account;
        if (!Current() || player.Closed || player.LeavingArea) return;
        revision = state.StatRevision; account = state.AccountRevision;
        if (revision != state.PresentedStatRevision)
        {
            await SendCharacterStats(player, PlayerStatChange.Minions);
            if (!Current()) return;
            await SendPlayerMana(player); await SendPlayerEnergyShield(player);
            if (Current() && !player.Closed && !player.LeavingArea) state.PresentedStatRevision = Math.Max(state.PresentedStatRevision, revision);
        }
        // Links already shown still need a removal when the last summon dies.
        if (player.Summons.PresentedOwnership.Count != 0 || player.Summons.Fighters.Count != 0
            || player.Golems.All.Count != 0 || player.Reservations.Fighters.Count != 0 || state.All.Count != 0)
            await SendSentinelOwnership(player, Current);
        if (!Current() || account == state.PresentedAccountRevision) return;
        if (!HardcoreProgressBlocked(player))
        {
            int level = player.Pools.Level;
            await CheckLevelAchievements(player, level);
            await BroadcastLevelChange(player, level);
            await GameEvents.RunPlayerLevelUp(player, level);
            if (state.PendingLevelBefore is int prev)
            {
                state.PendingLevelBefore = null;
                await GameEvents.RunLevelUp(player, prev, level);
            }
        }
        if (!Current()) return;
        await SynchronizeAccountLevel(player);
        if (Current() && !player.Closed && !player.LeavingArea) state.PresentedAccountRevision = Math.Max(state.PresentedAccountRevision, account);
    }
}
