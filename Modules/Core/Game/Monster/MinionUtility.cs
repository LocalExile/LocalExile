using GameServer.Core.Protocol.Instance;

static partial class Game
{
    const string BloodOfferingEffect = "BloodOffering";
    internal const int OfferingBaseRadius = 15;

    internal static bool IsOfferingEffect(string? effect) =>
        effect is "FleshOffering" or "BoneOffering" or "SpiritOffering" or BloodOfferingEffect;

    internal static bool MinionUtility(string? effect) => effect is "ConvocationOld" or "Convocation" or "SignalPrey"
        || IsOfferingEffect(effect);

    internal static int OfferingRadius(Player player, SupportedGem gem) =>
        SkillRadius(player, OfferingBaseRadius, gem.Stats, spell: true, gem.Effect);

    internal static bool CanTriggerOfferingLocked(Player player, SupportedGem gem, (int X, int Y) aim, uint target, double now)
    {
        var playerStats = PlayerStatValues(player);
        if (GolemStat(playerStats, Stat.OfferingSkillsDoNotRequireCorpses) != 0) return true;
        bool livingZombies = GolemStat(playerStats, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0;
        bool minionSkill = SkillsFor(player).HasType(gem.Effect, "Minion");
        bool cannotUseSpectreCorpses = GolemStat(gem.Stats, Stat.CannotUseSpectreCorpses) != 0;
        var first = player.Area.Monsters.GetValueOrDefault(target);
        if (first is not null && OfferingCorpseUsable(player, first, livingZombies, minionSkill, cannotUseSpectreCorpses))
            return true;
        return FindOfferingCorpse(player, aim, now, OfferingRadius(player, gem),
            livingZombies, minionSkill, cannotUseSpectreCorpses) is not null;
    }

    static IEnumerable<GolemState.Golem> UtilityFighters(Player player) =>
        player.Golems.All.Values.Concat(player.Summons.Fighters.Values).Concat(player.Reservations.Fighters.Values)
            .Where(g => !g.Monster.Dead && g.Monster.Life > 0);

    internal static async Task<bool> CastMinionUtility(Player player, ushort source, (int X, int Y) aim,
        uint target, int recovery, Func<bool> current)
    {
        var gem = SupportedSkill(player, source);
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (!MinionUtility(effect)) return false;
        bool recall = effect is "Convocation" or "ConvocationOld";
        double release = AreaTime(player) + (recall || effect == "SignalPrey" ? 0 : (CastMs(player, gem.Effect, source) ?? 1000) / 1000d);
        var lifetime = CombatLifetime;
        while (true)
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !current() || player.Closed
                || player.LeavingArea || player.PlayerLife == 0 || recovery != player.ActionInterruptionGeneration
                || !SameTriggerSource(gem, SupportedSkill(player, source))) return false;
            if (!player.Paused && AreaTime(player) >= release)
            {
                bool completed;
                using (ProjectileMutation(player, advance: false, phase: "minion utility"))
                {
                    if (effect == "SignalPrey") completed = SignalPreyLocked(player, source, gem, aim, target, release);
                    else if (!recall) completed = StartOfferingLocked(player, source, gem, effect!, aim, target, release, selfCast: true);
                    else
                    {
                        RecallMinionsLocked(player, gem, AreaTime(player));
                        completed = true;
                    }
                }
                if (completed) await PublishMinionOutcomes(player);
                return completed;
            }
            await AreaWait(PlayerUpdateRole.Minions, 25);
        }
    }

    static void QueueUtilityEffect(Player player, (int X, int Y) at, string art, double seconds, string log,
        uint parent = 0, byte flags0 = EffectObject.FixedRotation, float scale = 1)
    {
        uint effectId = player.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, art)
        {
            AnimatedFlags = 9,
            Flags0 = flags0,
            Parent = parent,
            Scale = scale,
        };
        AddTemporarySkillEffect(player, effectId, seconds);
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(effectId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()), log, WorldId: effectId, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(effectId), log + " wake", WorldId: effectId));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.AnimationUpdate(effectId, 0, 0, 1), log + " play", WorldId: effectId));
    }

    internal static void RecallMinionsLocked(Player player, SupportedGem gem, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        var playerPos = player.Walk.Position(now);
        QueueUtilityEffect(player, playerPos, "Metadata/Effects/Spells/convocation/convocation_player.ao",
            1.5, "Convocation caster effect", parent: player.Id);
        QueueUtilityEffect(player, playerPos, "Metadata/Effects/Spells/convocation/convocation.ao",
            1.5, "Convocation effect");
        double duration = SkillDurationModifiers.Seconds(GolemStat(gem.Stats, Stat.BaseSkillEffectDuration),
            n => GolemStat(playerStats, n), n => GolemStat(gem.Stats, n));
        double rate = GolemStat(gem.Stats, Stat.LifeRegenerationRatePerMinutePct)
            * Math.Max(0, 1 + GolemStat(playerStats, Stat.ConvocationBuffEffectPlusPct) / 100d);
        bool lockstepPresent = player.Connection.LockstepClient || player.Frames.Players().Any(p => p.Connection.LockstepClient);
        foreach (var minion in player.Minions.All)
        {
            var m = minion.Monster;
            if (m.Dead || m.Life == 0 || player.Summons.Definitions.GetValueOrDefault(minion.Id) is { Follows: false }
                || OwnedFighter(player, minion.Id) is { } whispering && HearsWhispers(whispering, now)) continue;
            var fighter = OwnedFighter(player, minion.Id);
            if (fighter is not null)
            {
                fighter.RecallUntil = now + duration;
                fighter.RecallRate = rate;
            }
            int bodySize = LivingCollision.Size(m);
            if (FindNextToPlayer(player, bodySize, minion.Id, requireClear: true) is not { } at) continue;
            int oldGen = m.ActionGeneration;
            int newGen = oldGen + 1;
            var queue = player.Minions.OutputQueue;
            bool preservedLiveFlinch = false;
            bool droppedExpiredFlinch = false;
            bool activeFlinchQueued = false;
            GolemActionClock? active = null;
            bool hasActive = fighter is not null && GolemActionClocks.TryGetValue(fighter, out active);
            int expectedFlinchGen = hasActive && active!.Generation < oldGen ? active.Generation + 1 : 0;
            for (int i = 0; i < queue.Count; i++)
            {
                var queued = queue[i];
                if (queued.TargetId != minion.Id || queued.Kind != PlayerMinions.OutputKind.Flinch) continue;
                if (expectedFlinchGen != 0 && queued.Action == expectedFlinchGen) activeFlinchQueued = true;
                if (queued.Action != oldGen) continue;
                if (queued.Until > now)
                {
                    queue[i] = queued with { Action = newGen };
                    preservedLiveFlinch = true;
                }
                else
                {
                    droppedExpiredFlinch = true;
                }
            }
            if (fighter is not null)
            {
                bool forceEnd = !preservedLiveFlinch && droppedExpiredFlinch && activeFlinchQueued;
                bool actionLiveOnClient = hasActive && !active!.ActionEndedSent
                    && ((active.Generation == oldGen && now >= m.FlinchUntil) || forceEnd);
                if (hasActive)
                {
                    if (active!.Charge is not null)
                        EndSpectreShieldCharge(player, fighter, active, now, rate: 1, forceEnd: forceEnd);
                    else if (actionLiveOnClient && active.IsBlight)
                    {
                        active.ActionEndedSent = true;
                        queue.Add(new(InstanceProtocol.ActionEnded(fighter.Id), null, fighter.Id, m, WorldId: fighter.Id));
                    }
                }
                bool endedChannel = StopEldritchEyeChannelLocked(player, fighter, now, forceEnd: forceEnd);
                if (!endedChannel && fighter.Definition.Id == "AnimateGuardianAltX" && lockstepPresent && actionLiveOnClient)
                    queue.Add(new(InstanceProtocol.ActionEnded(fighter.Id), GuardianSmiteEndedLog, fighter.Id, m, WorldId: fighter.Id));
                GolemActionClocks.Remove(fighter);
            }
            m.Walk = player.NewMonsterWalk(minion.Id, at.X, at.Y, Math.Max(m.Walk.Speed, 1), bodySize, false);
            m.ActionGeneration = newGen; m.LastTarget = null; m.BusyUntil = preservedLiveFlinch ? Math.Max(now, m.FlinchUntil) : now;
            if (fighter is not null)
            {
                fighter.Pending = null; fighter.Repeat = null; fighter.Target = 0; fighter.LastStep = now;
                fighter.Pulses.RemoveAll(p => p.Follows);
            }
            queue.Add(PlayerMinions.Output.Teleport(minion.Id, m, at, "Convocation recall"));
        }
    }

    static GolemState.Golem? LivingOfferingZombie(Player player, SpawnedMonster corpse, bool livingZombies) =>
        livingZombies && !corpse.Dead && corpse.Life > 0
        && player.Summons.Fighters.GetValueOrDefault(corpse.ObjectId) is { Definition.Kind: "Zombie" } zombie
        && ReferenceEquals(zombie.Monster, corpse) && GolemCurrent(player, zombie) ? zombie : null;

    static bool OfferingCorpseUsable(Player player, SpawnedMonster corpse, bool livingZombies, bool minionSkill,
        bool cannotUseSpectreCorpses) => !corpse.CorpseConsumed && !corpse.Ailments.Shattered
        && (LivingOfferingZombie(player, corpse, livingZombies) is not null || corpse.Hostile && corpse.Dead
            && CorpseTypeAllowsUse(corpse, minionSkill, cannotUseSpectreCorpses));

    static SpawnedMonster? FindOfferingCorpse(Player player, (int X, int Y) aim, double now,
        double radius, bool livingZombies, bool minionSkill, bool cannotUseSpectreCorpses) =>
        player.Area.Monsters.Values.Where(m => OfferingCorpseUsable(player, m, livingZombies, minionSkill, cannotUseSpectreCorpses)
            && Dist(m.Walk.Position(now), aim) <= radius)
            .MinBy(m => Dist(m.Walk.Position(now), aim));

    internal static bool StartOfferingLocked(Player player, ushort source, SupportedGem gem, string effect,
        (int X, int Y) aim, uint target, double now, bool selfCast = false, bool fromPlacement = false,
        TotemState.Totem? totem = null)
    {
        var playerStats = CharacterPlayerStats(player);
        bool livingZombies = GolemStat(playerStats, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0;
        bool minionSkill = SkillsFor(player).HasType(gem.Effect, "Minion");
        bool cannotUseSpectreCorpses = GolemStat(gem.Stats, Stat.CannotUseSpectreCorpses) != 0;
        bool Usable(SpawnedMonster corpse) => OfferingCorpseUsable(player, corpse, livingZombies, minionSkill, cannotUseSpectreCorpses);
        int radius = OfferingRadius(player, gem);
        var first = player.Area.Monsters.GetValueOrDefault(target);
        if (first is null || !Usable(first)) first = FindOfferingCorpse(player, aim, now, radius, livingZombies,
            minionSkill, cannotUseSpectreCorpses);
        if (first is null && GolemStat(playerStats, Stat.OfferingSkillsDoNotRequireCorpses) == 0) return false;
        bool blood = effect == BloodOfferingEffect;
        var centre = first?.Walk.Position(now) ?? aim;
        var corpses = player.Area.Monsters.Where(p => Usable(p.Value) && Dist(p.Value.Walk.Position(now), centre) <= radius)
            .OrderBy(p => ReferenceEquals(p.Value, first) ? 0 : 1).ThenBy(p => Dist(p.Value.Walk.Position(now), centre))
            .Take(blood ? 4 : 5).ToArray();
        string kind = effect switch
        {
            "FleshOffering" => "flesh",
            "BoneOffering" => "bone",
            BloodOfferingEffect => "blood",
            _ => "spirit",
        };
        string dir = kind switch
        {
            "flesh" => "offering_offensive",
            "bone" => "offering_defensive",
            _ => "offering_" + kind,
        };
        string burstAo = $"Metadata/Effects/Spells/{dir}/Goresplosion.ao";
        string castAo = $"Metadata/Effects/Spells/{dir}/{(blood ? "rig_base" : "offering_offensive_souls")}.ao";
        string auraAo = effect == "FleshOffering"
            ? $"Metadata/Effects/Spells/{dir}/offering_offensive_effect.ao"
            : $"Metadata/Effects/Spells/{dir}/rig.ao";
        foreach (var (id, corpse) in corpses)
        {
            var corpseAt = corpse.Walk.Position(now);
            corpse.CorpseConsumed = true;
            if (totem is null)
            {
                NoteCorpseConsumedLocked(player, corpse);
                player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
            }
            if (LivingOfferingZombie(player, corpse, livingZombies) is { } zombie)
            {
                GolemDieLocked(player, zombie, now, emitLife: false);
                RemoveSummonLocked(player, zombie, now);
            }
            else
            {
                player.Area.Monsters.Remove(id);
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), "Offering corpse consumed", WorldId: id, RemovesObject: true));
            }
            QueueUtilityEffect(player, corpseAt, burstAo, 1.5, "Offering corpse burst");
        }
        QueueUtilityEffect(player, centre, castAo, 1.5, "Offering souls effect");
        QueueUtilityEffect(player, centre, auraAo, 1.5, "Offering area effect");
        int extra = Math.Max(0, corpses.Length - 1);
        double duration = SkillDurationModifiers.Seconds(GolemStat(gem.Stats, Stat.BaseSkillEffectDuration)
                + extra * GolemStat(gem.Stats, Stat.OfferingSkillEffectDurationPerCorpse),
            n => GolemStat(playerStats, n) + (n == Stat.SkillEffectDurationPlusPct ? GolemStat(playerStats, Stat.OfferingDurationPlusPct)
                + GolemStat(playerStats, Stat.Of(kind + "_offering_duration_+%")) : 0), n => GolemStat(gem.Stats, n));
        int increase = GolemStat(playerStats, Stat.OfferingSpellsEffectPlusPct)
            + GolemStat(playerStats, Stat.Of(kind + "_offering_effect_+%")) + GolemStat(gem.Stats, Stat.OfferingSpellsEffectPlusPct);
        double scale = Math.Max(0, 1 + increase / 100d);
        Dictionary<uint, int> stats = [], baseStats = [];
        void Add(uint to, uint from, int bonus = 0)
        {
            baseStats[to] = GolemStat(gem.Stats, from) + bonus;
            stats[to] = ActorScale.Saturate((long)Math.Floor(baseStats[to] * scale));
        }
        ushort buff;
        if (effect == "FleshOffering")
        {
            buff = 295;
            Add(Stat.AttackSpeedPlusPct, Stat.AttackSpeedPlusPctGrantedFromSkill, GolemStat(playerStats, Stat.FleshOfferingAttackSpeedPlusPct));
            Add(Stat.CastSpeedPlusPct, Stat.CastSpeedPlusPctGrantedFromSkill); Add(Stat.BaseMovementVelocityPlusPct, Stat.BaseMovementVelocityPlusPct);
        }
        else if (effect == "BoneOffering")
        {
            buff = 296;
            Add(Stat.MonsterBaseBlockPct, Stat.MonsterBaseBlockPct, GolemStat(playerStats, Stat.BoneOfferingBlockChancePlusPct));
            Add(Stat.BaseSpellBlockPct, Stat.BaseSpellBlockPct);
            Add(Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently, Stat.MinionLifeRegenerationRatePerMinutePctIfBlockedRecently);
        }
        else if (blood)
        {
            buff = 850;
            int percent = GolemStat(gem.Stats, Stat.BloodOfferingPctOfLifeToLose);
            // Traps and mines have one life. A totem sacrifices its own life pool.
            uint casterLife = totem?.Life ?? (fromPlacement ? 1u : player.PlayerLife);
            uint sacrificed = (uint)Math.Min(Math.Max(0L, (long)casterLife - 1), (long)casterLife * percent / 100);
            if (totem is not null && sacrificed > 0)
            {
                totem.Life -= sacrificed;
                player.Area.Life.Set(totem.Id, AreaLife.LifePool, totem.Life);
            }
            else if (!fromPlacement && totem is null) player.PlayerLife -= sacrificed;
            double regenPerMinute = sacrificed * GolemStat(gem.Stats, Stat.BloodOfferingPctOfLostLifeToRegenerateAsLifePerSecond)
                * .6 * (1 + corpses.Length * GolemStat(gem.Stats, Stat.BloodOfferingLifeRegeneratedPlusPctFinalPerCorpse) / 100d);
            Add(Stat.BaseLifeRegenerationRatePerMinute, Stat.BaseLifeRegenerationRatePerMinute,
                ActorScale.Saturate((long)Math.Floor(regenPerMinute)));
            Add(Stat.DamagePlusPct, Stat.DamagePlusPct);
        }
        else
        {
            buff = 663;
            Add(Stat.CriticalStrikeChancePlusPct, Stat.SpiritOfferingCriticalStrikeChancePlusPct);
            Add(Stat.BaseCriticalStrikeMultiplierPlus, Stat.SpiritOfferingCriticalStrikeMultiplierPlus);
        }
        // An offering that ran out this frame still kills (Death Offering) before the recast clears its buff.
        KillMinionsOfExpiredOfferingsLocked(player, now);
        if (player.PlayerLife == 0)
        {
            MinionUtilityTick(player, now);
            return true;
        }
        foreach (var fighter in UtilityFighters(player))
            if (fighter.UtilityBuffs.Remove(buff, out _)) player.Area.Buffs.Clear(fighter.Id, buff, player.Id);
        var all = player.Summons.Offerings;
        all.RemoveAll(o => o.Effect == effect || now >= Math.Max(o.Until, o.OwnerUntil));
        int limit = OfferingLimit(playerStats);
        while (all.Count >= limit) all.RemoveAt(0);
        all.Add(new(effect, now + duration, buff, source, stats, baseStats, increase)
        {
            AlsoAffectsOwner = GolemStat(gem.Stats, Stat.OfferingsAlsoBuffYou) != 0,
            OwnerUntil = now + duration / RecipientEffectTime.Rate(1, playerStats.GetValueOrDefault),
        });
        MinionUtilityTick(player, now);
        if (selfCast && GolemStat(gem.Stats, Stat.SupportTriggerGreatAvalancheOnOfferingChancePct) > 0)
            TriggerHivebornLocked(player, gem, centre, now);
        return true;
    }

    static int OfferingLimit(IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.AllowMultipleOfferings) != 0 ? int.MaxValue
            : GolemStat(stats, Stat.Allow2Offerings) != 0 ? 2 : 1;

    static Dictionary<uint, int> MinionOfferingStats(Player player, double now)
    {
        var stats = new Dictionary<uint, int>();
        foreach (var offering in player.Summons.Offerings.Where(o => o.Until > now))
            foreach (var (key, value) in offering.Stats) stats[key] = stats.GetValueOrDefault(key) + value;
        return stats;
    }

    // Catarina bloodline (Death Offering): when an Offering runs out of time, the affected damageable targets
    // (minions, and the owner under Mistress of Sacrifice / OfferingsAlsoBuffYou) die (or drop to 1 life in safe hubs).
    // Only natural expiry counts (a recast, the offering limit or the owner's death remove offerings elsewhere). The stat
    // is read only once an offering has actually expired, so there is no per-tick cost otherwise.
    static void KillMinionsOfExpiredOfferingsLocked(Player player, double now)
    {
        var offerings = player.Summons.Offerings;
        if (player.PlayerLife == 0 || offerings.Count == 0) return;
        List<(SummonedMinions.Offering Offering, bool Owner, bool Minions)>? expired = null;
        foreach (var o in offerings)
        {
            bool owner = !o.OwnerExpired && now >= o.OwnerUntil;
            bool minions = !o.MinionsExpired && now >= o.Until;
            if (!owner && !minions) continue;
            o.OwnerExpired |= owner;
            o.MinionsExpired |= minions;
            (expired ??= []).Add((o, owner, minions));
        }
        if (expired is null) return;
        var playerStats = CharacterPlayerStats(player);
        if (GolemStat(playerStats, Stat.OfferingsKillAffectedDamagableTargetsWhenOfferingDurationExpires) == 0) return;
        foreach (var fighter in UtilityFighters(player).ToArray())
            if (expired.Any(o => o.Minions && fighter.UtilityBuffs.ContainsKey(o.Offering.Buff)) && !fighter.Monster.Dead && !GolemCannotBeDamaged(fighter))
                GolemDieLocked(player, fighter, now);
        bool allAffectOwner = GolemStat(playerStats, Stat.OfferingsAlsoBuffYou) != 0;
        bool affectsOwner = expired.Any(o => o.Owner && (allAffectOwner || o.Offering.AlsoAffectsOwner
            || player.Summons.PlayerOfferingBuffs.TryGetValue(o.Offering.Buff, out var sent) && ReferenceEquals(sent.Offering, o.Offering)));
        if (!affectsOwner || player.PlayerLife == 0 || player.Immune || InGracePeriod(player)
            || GolemStat(playerStats, Stat.BaseCannotBeDamaged) != 0) return;
        if (IsNonCombatHub(player))
        {
            if (player.PlayerLife > 1)
            {
                player.PlayerLife = 1;
                if (player.Frames.Area is { } area) area.Life.Changed(player);
                else ProjectilesFor(player).EnqueueLater(() => SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "life after Death Offering"));
            }
            return;
        }
        player.PlayerLife = 0;
        player.EnergyShield.Empty();
        player.Frames.Area?.Life.Changed(player);
        int deathEpoch = player.IncomingHitEpoch;
        ProjectilesFor(player).EnqueueLater(() => PlayerDiedAtEpoch(player, "death from expired Death Offering", deathEpoch));
    }

    /// <summary>A minion that takes no damage: undamageable by kind (Agony Crawler, Skitterbots), flagged "cannot be
    /// damaged", or damage immune (item Harbingers, spectre ground hexes).</summary>
    // Also read while a minion is being summoned, before its monster exists: then only its kind decides.
    internal static bool GolemCannotBeDamaged(GolemState.Golem g) =>
        GolemUndamageableKind(g) || g.Monster is { } m && (m.Effects[Stat.BaseCannotBeDamaged] > 0 || m.DamageImmune);

    internal static void MinionUtilityTick(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
        MinionTacticsTick(player, now);
        if (player.PlayerLife == 0) player.Summons.Offerings.Clear();
        KillMinionsOfExpiredOfferingsLocked(player, now);
        player.Summons.Offerings.RemoveAll(o => now >= Math.Max(o.Until, o.OwnerUntil));
        if (player.PlayerLife == 0) player.Summons.Offerings.Clear();
        // Read only when an offering or a fighter needs it: a full stat build each tick (~66 a second) was most of an idle
        // player's stat builds and allocation (live 2026-11-20).
        Dictionary<uint, int>? stats = null;
        Dictionary<uint, int> Player() => stats ??= new Dictionary<uint, int>(CharacterPlayerStats(player));
        if (player.Summons.Offerings.Count > 1)
        {
            int limit = OfferingLimit(Player());
            while (player.Summons.Offerings.Count > limit) player.Summons.Offerings.RemoveAt(0);
        }
        SelfOfferingTick(player, Player, now);
        foreach (var fighter in UtilityFighters(player))
        {
            var offerings = player.Summons.Offerings;
            foreach (var (row, instance) in fighter.UtilityBuffs.ToArray())
                if (!offerings.Any(o => o.Buff == row && o.Until > now))
                { player.Area.Buffs.Clear(fighter.Id, row, player.Id); fighter.UtilityBuffs.Remove(row); }
            foreach (var offering in offerings)
                if (offering.Until > now && !fighter.UtilityBuffs.ContainsKey(offering.Buff))
                {
                    fighter.UtilityBuffs[offering.Buff] = 1;
                    player.Area.Buffs.Set(fighter.Id, new(offering.Buff, player.Id, offering.Source, U68: Buff.Seconds(offering.Until - now)));
                }
            var offered = MinionOfferingStats(player, now);
            if (fighter.Utility.Count == offered.Count && offered.All(p => fighter.Utility.GetValueOrDefault(p.Key) == p.Value)) continue;
            fighter.Utility = offered; fighter.InputHash = 0;
            RefreshGolemLocked(player, fighter, Player());
        }
    }

    static void AddSelfOfferingStats(Player player, StatMap stats)
    {
        if (player.PlayerLife > 0)
            foreach (var (key, value) in player.Summons.PlayerOfferingStats)
                stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
    }

    static void SelfOfferingTick(Player player, Func<IReadOnlyDictionary<uint, int>> stats, double now)
    {
        var state = player.Summons;
        if (state.Offerings.Count == 0 && state.PlayerOfferingBuffs.Count == 0 && state.PlayerOfferingStats.Count == 0) return;
        var playerStats = stats();
        bool allAffectOwner = GolemStat(playerStats, Stat.OfferingsAlsoBuffYou) != 0;
        bool AffectsOwner(SummonedMinions.Offering offering) =>
            offering.OwnerUntil > now && (allAffectOwner || offering.AlsoAffectsOwner);
        foreach (var (row, sent) in state.PlayerOfferingBuffs.ToArray())
            if (!AffectsOwner(sent.Offering) || !state.Offerings.Contains(sent.Offering))
            {
                player.Area.Buffs.Clear(player.Id, row, player.Id);
                state.PlayerOfferingBuffs.Remove(row);
            }
        foreach (var offering in state.Offerings)
            if (AffectsOwner(offering) && !state.PlayerOfferingBuffs.ContainsKey(offering.Buff))
            {
                state.PlayerOfferingBuffs[offering.Buff] = (offering, 1);
                player.Area.Buffs.Set(player.Id, new(offering.Buff, player.Id, offering.Source, U68: Buff.Seconds(offering.OwnerUntil - now)));
            }
        Dictionary<uint, int> next = [];
        foreach (var offering in state.Offerings)
        {
            if (!AffectsOwner(offering)) continue;
            double scale = Math.Max(0, 1 + (offering.EffectIncrease + GolemStat(playerStats, Stat.SelfOfferingEffectPlusPct)) / 100d);
            foreach (var (name, value) in offering.BaseStats)
            {
                uint stat = name;
                if (stat == Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently)
                {
                    if (!player.RecentEvents.Happened(StatConditions.Blocked, now)) continue;
                    stat = Stat.LifeRegenerationRatePerMinutePct;
                }
                GolemAdd(next, stat, ActorScale.Saturate((long)Math.Floor(value * scale)));
            }
        }
        if (next.Count == state.PlayerOfferingStats.Count
            && next.All(p => state.PlayerOfferingStats.GetValueOrDefault(p.Key) == p.Value)) return;
        state.PlayerOfferingStats = next;
        state.OfferingRevision++; MarkPlayerStats(player, PlayerStatStep.Offerings);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        player.Minions.StatRevision++;
    }
}
