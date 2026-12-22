using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly RuleTable<GolemState.Golem, TimedLifeRecovery> MinionFlaskShieldRegeneration = new();
    static readonly RuleTable<GolemState.Golem, HashSet<SpawnedMonster>> MinionFlaskDespairTargets = new();
    static IEnumerable<GolemState.Golem> FlaskMinions(Player player, bool raisedOnly)
    {
        IEnumerable<GolemState.Golem> minions = player.Summons.Fighters.Values;
        if (!raisedOnly) minions = minions.Concat(player.Golems.All.Values).Concat(player.Reservations.Fighters.Values);
        return minions.Where(minion => !minion.Monster.Dead && minion.Monster.Life > 0 && GolemCurrent(player, minion)
            && (!raisedOnly || minion.Definition.Kind is "Zombie" or "Spectre"));
    }

    static bool CanRecoverRaisedMinionsWithFlask(Player player, Flasks.Flask flask,
        IReadOnlyDictionary<uint, int> local, Func<uint, int> character)
    {
        if (character(Stat.FlasksApplyToYourZombiesAndSpectres) == 0) return false;
        bool grantsCharges = ChargesOnFlaskUse.Any(entry => local.GetValueOrDefault(entry.Stat) > 0);
        return (flask.LifePerUse > 0 || grantsCharges)
            && FlaskMinions(player, raisedOnly: true).Any(minion => grantsCharges || CanUseMinionLifeFlask(minion, character));
    }

    static bool CanUseMinionLifeFlask(GolemState.Golem minion, Func<uint, int> character) =>
        minion.Monster.Life < minion.Monster.MaxLife
        || MinionFlaskStat(minion, character, Stat.LifeFlaskEffectsAreNotRemovedAtFullLife) > 0;

    static bool ApplyMinionRecoveryFlasksLocked(Player player, Item flask, byte slot, Flasks.Flask type,
        FlaskRecovery.Use recovery, IReadOnlyDictionary<uint, int> local, bool copyLife, double toAllies,
        int manaFlaskLifePct, Func<uint, int> character, double now)
    {
        if (character(Stat.FlasksApplyToYourZombiesAndSpectres) != 0)
        {
            foreach (var minion in FlaskMinions(player, raisedOnly: true))
            {
                GrantMinionFlaskChargesLocked(player, minion, local, now);
                if (type.LifePerUse > 0)
                    ApplyMinionRecoveryFlaskLocked(player, minion, flask, slot, type, local, character, now);
            }
            return false;
        }
        bool hasDirect = type.LifePerUse > 0;
        double suffixShare = hasDirect ? (local.GetValueOrDefault(Stat.LocalFlaskMinionHealPct)
            + (long)character(Stat.FlaskMinionHealPct)) / 100d : 0;
        if (!hasDirect && !copyLife && manaFlaskLifePct <= 0) return false;
        if (toAllies <= 0 && suffixShare <= 0) return false;
        double manaFlaskInstant = manaFlaskLifePct > 0 && player.PlayerMaxLife > 0
            ? Math.Floor(player.PlayerMaxLife * (manaFlaskLifePct / 100d) * toAllies) : 0;
        double copySeconds = recovery.ManaSeconds ?? recovery.Seconds;
        var origin = player.Walk.Position(now);
        foreach (var minion in FlaskMinions(player, raisedOnly: false))
        {
            bool inRadius = toAllies > 0
                && Dist(minion.Monster.Walk.Position(now), origin) <= AllyFlaskRadius
                && minion.Monster.Effects[Stat.CannotBeAffectedByFlasks] == 0;
            double directShare = suffixShare;
            if (inRadius && hasDirect) directShare = Math.Max(directShare, toAllies);
            double copiedShare = inRadius && copyLife ? toAllies : 0;
            double extraInstant = inRadius ? manaFlaskInstant : 0;
            if (directShare <= 0 && copiedShare <= 0 && extraInstant <= 0) continue;
            // One recovery batch per own minion: the suffix and The Druggery share do not stack on the same minion.
            StartMinionRecoveryFlaskLocked(player, minion, slot, recovery, now, directShare,
                extraInstantLife: extraInstant, copiedLife: recovery.Mana * copiedShare, copiedLifeSeconds: copySeconds);
        }
        return true;
    }

    static void ApplyMinionRecoveryFlaskLocked(Player player, GolemState.Golem minion, Item flask, byte slot,
        Flasks.Flask type, IReadOnlyDictionary<uint, int> local, Func<uint, int> character, double now)
    {
        var recovery = FlaskRecovery.For(type, flask, local, stat => MinionFlaskStat(minion, character, stat),
            minion.Monster.Life, minion.Monster.MaxLife, finalMultiplier: MapFlaskEffectMultiplier(player));
        StartMinionRecoveryFlaskLocked(player, minion, slot, recovery, now,
            recoveryAtEndPct: local.GetValueOrDefault(Stat.LocalUniqueFlaskRecoverPctMaximumLifeWhenEffectReachesDuration));
    }

    static int MinionFlaskStat(GolemState.Golem minion, Func<uint, int> character, uint stat) =>
        minion.Monster.Effects[stat] + (stat switch
        {
            Stat.FlaskDurationPlusPct => character(Stat.FlaskDurationOnMinionsPlusPct),
            Stat.LifeFlaskEffectsAreNotRemovedAtFullLife => character(stat),
            _ => 0,
        });

    static async Task UseParentFlasksOnSummon(Player player, GolemState.Golem minion)
    {
        if (GolemStat(minion.Player, Stat.MinionsUseParentsFlasksOnSummon) == 0) return;
        var lifetime = CombatLifetime;
        await ChangeFlaskBar(player, inventory =>
        {
            using var mutation = ProjectileMutation(player, advance: false, phase: "minion flask use");
            if (!ReferenceEquals(lifetime, CombatLifetime) || !GolemCurrent(player, minion)
                || player.PlayerLife == 0 || minion.Monster.Dead || minion.Monster.Life == 0) return null;
            var stats = CharacterPlayerStats(player);
            if (GolemStat(stats, Stat.MinionsUseParentsFlasksOnSummon) == 0) return null;
            int GetOwner(uint stat) => GolemStat(stats, stat);
            int GetCharges(uint stat) => stat == Stat.FlaskChargesUsedPlusPct ? GetOwner(Stat.MinionFlaskChargesUsedPlusPct) : 0;
            var catalog = ItemsFor(player);
            List<InventoryItem> spent = [];
            double now = AreaTime(player);
            foreach (var flask in inventory.Items(PlayerInventories.Flask))
            {
                if (MagebloodBlocksFlaskUse(player, flask.Item, stats.GetValueOrDefault)
                    || IsFlaskSlotBlockedByAffix((uint)flask.X, stats.GetValueOrDefault)
                    || catalog.ByHash(flask.Item.TypeHash) is not { } type
                    || catalog.FlaskChargesOf(type) is not { } native) continue;
                var utility = catalog.UtilityFlaskOf(type);
                if (utility is not null && stats.GetValueOrDefault(Stat.DisableUtilityFlasks) != 0) continue;
                var recovery = catalog.FlaskOf(type);
                var local = ItemModStats.Local(flask.Item, catalog.Mods);
                int worms = local.GetValueOrDefault(Stat.LocalNumberOfBloodwormsToSpawnOnFlaskUse);
                if (utility is null && (recovery is not { LifePerUse: > 0 }
                    || worms <= 0 && !CanUseMinionLifeFlask(minion, GetOwner))) continue;
                var cost = FlaskCharges.Of(native, local, GetCharges);
                if (flask.Item.Charges < cost.ChargesPerUse) continue;
                bool accepted = false;
                bool decayed = false;
                var paid = inventory.ChangeUnsaved(PlayerInventories.Flask, flask.Id, item =>
                {
                    if (Flasks.Spend(item, cost) is not { } next) return item;
                    accepted = true;
                    var used = DecayFlaskEnchantment(next, catalog);
                    decayed = !ReferenceEquals(used, next);
                    return used;
                });
                if (decayed) inventory.SaveUnsaved();
                if (!accepted || paid is null) continue;
                spent.Add(paid);
                EffectRules.FlaskUsed(player);
                QueueWrithingWorms(player, worms, now, minion.Monster.Walk.Position(now));
                if (utility is not null)
                    ApplyMinionUtilityFlaskLocked(player, minion, paid, type, utility, local, GetOwner, now);
                else if (recovery is not null)
                    ApplyMinionRecoveryFlaskLocked(player, minion, paid.Item, paid.X, recovery, local, GetOwner, now);
            }
            return ([.. spent.Select(flask => flask.Id)], spent);
        }, spent => $"0x00c6 flask charges (minion 0x{minion.Id:x} used {spent.Count} flasks)");
    }

    static void StartMinionRecoveryFlaskLocked(Player player, GolemState.Golem minion, byte slot,
        FlaskRecovery.Use recovery, double now, double share = 1, int recoveryAtEndPct = 0,
        double extraInstantLife = 0, double copiedLife = 0, double copiedLifeSeconds = 0)
    {
        RecoverMinionLifeLocked(player, minion, (long)Math.Min(long.MaxValue,
            Math.Floor(recovery.InstantLife * share + extraInstantLife)));
        if (minion.Monster.Life == minion.Monster.MaxLife && !recovery.LifeStaysAtFull) return;
        var life = recovery with
        {
            Life = recovery.Life * share,
            Mana = 0,
            ManaAtEnd = 0,
        };
        var effects = Flasks.RecoveryEffects(life, slot, now, () => player.NextBuff++, FlaskEffectLifeBuffRow, FlaskEffectManaBuffRow);
        if (recoveryAtEndPct > 0 && effects.FindIndex(static effect => effect.LifePerSecond > 0) is >= 0 and var lifeEffect)
            effects[lifeEffect] = effects[lifeEffect] with { RecoverLifeAtEndPct = recoveryAtEndPct };
        foreach (var effect in effects)
        {
            (minion.RecoveryFlasks ??= new()).Start(effect);
            if (FlaskBuffs && effect.Buff != 0 && effect.BuffRow != 0)
                player.Area.Buffs.Set(minion.Id, Flasks.Buff(player.Id, effect.Buff, effect.BuffRow, slot,
                    effect.Ends - now, [(uint)Math.Clamp(Math.Round(effect.LifePerSecond * 60), 0, uint.MaxValue)]));
        }
        if (recovery.ExtraLife > 0)
            (minion.RecoveryFlasks ??= new()).Start(new(slot, 0, 0, recovery.ExtraLife * share / FlaskRecovery.ExtraLifeSeconds,
                0, now, now + FlaskRecovery.ExtraLifeSeconds));
        if (copiedLife > 0 && copiedLifeSeconds > 0)
            foreach (var effect in CopiedManaLifeEffects(recovery, copiedLife, copiedLifeSeconds, slot, now))
                (minion.RecoveryFlasks ??= new()).Start(effect);
    }

    static double AdvanceMinionRecoveryFlasksLocked(Player player, GolemState.Golem minion, double from, double to)
    {
        if (minion.RecoveryFlasks is not { } recovery) return 0;
        var result = recovery.Advance(from, to);
        ClearMinionRecoveryFlaskBuffs(player, minion, result.Ended);
        if (!recovery.Any) minion.RecoveryFlasks = null;
        foreach (var effect in result.Ended)
            if (effect.RecoverLifeAtEndPct > 0)
                RecoverMinionLifeLocked(player, minion, (long)minion.Monster.MaxLife * effect.RecoverLifeAtEndPct / 100);
        return LifeRecovery.NonLeechBlocked(key => minion.Monster.Effects[key]) ? 0 : result.Life;
    }

    static void EndMinionRecoveryFlasksLocked(Player player, GolemState.Golem minion, Func<Flasks.Effect, bool> predicate)
    {
        if (minion.RecoveryFlasks is not { } recovery) return;
        ClearMinionRecoveryFlaskBuffs(player, minion, recovery.End(predicate));
        if (!recovery.Any) minion.RecoveryFlasks = null;
    }

    static void ClearMinionRecoveryFlaskBuffs(Player player, GolemState.Golem minion, IEnumerable<Flasks.Effect> ended)
    {
        foreach (var effect in ended)
            if (effect.BuffRow != 0) player.Area.Buffs.Clear(minion.Id, effect.BuffRow, player.Id, tag: effect.Buff);
    }

    static void ApplyMinionUtilityFlaskLocked(Player player, GolemState.Golem minion, InventoryItem flask,
        ItemCatalog.BaseType type, UtilityFlasks.Utility utility, IReadOnlyDictionary<uint, int> local,
        Func<uint, int> character, double now)
    {
        int MinionStat(uint stat) => MinionFlaskStat(minion, character, stat);
        double mapEffect = MapFlaskEffectMultiplier(player);
        var (stats, seconds) = ItemUtilityFlaskFor(utility, flask.Item, local, MinionStat, finalMultiplier: mapEffect);
        int heal = local.GetValueOrDefault(Stat.LocalUniqueFlaskInstantlyRecoversPctMaximumLife);
        int selfChaos = local.GetValueOrDefault(Stat.LocalUniqueFlaskChaosDamagePctOfMaximumLifeToDealPerMinuteWhileHealing);
        int flatSelfChaos = local.GetValueOrDefault(Stat.LocalChaosDamageTakenPerMinuteDuringFlaskEffect);
        double power = heal > 0 || selfChaos > 0 || flatSelfChaos > 0 ? FlaskEffectScaling.Multiplier(MinionStat,
            localIncrease: local.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct), finalMultiplier: mapEffect) : 1;
        if (heal > 0)
        {
            long amount = (long)Math.Min(long.MaxValue, Math.Floor(minion.Monster.MaxLife * (double)heal * power / 100));
            RecoverMinionLifeLocked(player, minion, amount);
        }
        if (local.GetValueOrDefault(Stat.LocalUniqueRemoveLifeAndRegenEsFromRemovedLife) != 0
            && local.GetValueOrDefault(Stat.LocalUniqueRegenEsFromRemovedLifeDurationMs) is > 0 and var durationMs
            && minion.Monster.Life > 1)
        {
            double durationSeconds = durationMs / 1000d;
            MinionFlaskShieldRegeneration.GetOrCreateValue(minion).Begin(now, durationSeconds,
                (minion.Monster.Life - 1) / durationSeconds);
            minion.Monster.Life = 1;
            player.Minions.OutputQueue.Add(new([], "minion flask removes life", minion.Id, minion.Monster, PlayerMinions.OutputKind.Life));
        }
        var effects = minion.UtilityFlasks ??= new();
        AccrueUtilityFlaskDamage(effects, minion.Monster.MaxLife, now);
        if (effects.Of(flask.Id) is { } previous) ClearMinionUtilityFlaskBuffs(player, minion, previous);
        var effect = new UtilityFlasks.Active(flask.Id, flask.X, type.Name, utility, player.NextBuff++,
            utility.Extra is null ? null : player.NextBuff++, stats, now, now + seconds)
        {
            LocalStats = local,
            SelfChaosDamageLifePctPerMinute = UtilityFlasks.Scale(Math.Max(0, selfChaos), power),
            SelfChaosDamageFlatPerMinute = UtilityFlasks.Scale(Math.Max(0, flatSelfChaos), power),
        };
        effects.Start(effect);
        uint duration = Buff.Seconds(seconds);
        player.Area.Buffs.Set(minion.Id, new(utility.BuffRow, player.Id, U68: duration, Tag: effect.Buff));
        if (utility.Extra is { } extra && effect.ExtraBuff is ushort tag)
            player.Area.Buffs.Set(minion.Id, new(extra.BuffRow, player.Id, U68: duration, Tag: tag));
        RefreshMinionFlaskStatsLocked(player, minion, now);
        UpdateMinionFlaskDespairLocked(player, minion, now);
        GrantMinionFlaskChargesLocked(player, minion, local, now);
    }

    static void GrantMinionFlaskChargesLocked(Player player, GolemState.Golem minion,
        IReadOnlyDictionary<uint, int> local, double now)
    {
        foreach (var (stat, charge) in ChargesOnFlaskUse)
            if (local.GetValueOrDefault(stat) is > 0 and var count)
                GrantMinionChargeLocked(player, minion, charge, count, now);
    }

    static void RefreshMinionFlaskStatsLocked(Player player, GolemState.Golem minion, double now)
    {
        if (!GolemCurrent(player, minion) || minion.Monster.Dead) return;
        RefreshGolemLocked(player, minion, minion.Player, now);
        var body = minion.Monster;
        body.Walk.SetSpeed(GolemWalkSpeed(minion, now, MonsterActionFactor(body, now)), now);
    }

    static IReadOnlyList<UtilityFlasks.Source> MinionUtilityFlaskSources(Player player, GolemState.Golem minion, double now)
    {
        var direct = minion.UtilityFlasks?.Sources(now);
        if (player.Links.Flasks.Count == 0 || minion.Id == 0) return direct ?? [];
        var linked = player.Links.Flasks.Where(flask => flask.Target == minion.Id && now < flask.Until)
            .SelectMany(flask => flask.Stats);
        return direct is null ? [.. linked] : [.. direct, .. linked];
    }

    static void EndMinionUtilityFlasksLocked(Player player, GolemState.Golem minion, double now, bool all = false)
    {
        if (minion.UtilityFlasks is not { } effects) return;
        if (!all) AccrueUtilityFlaskDamage(effects, minion.Monster.MaxLife, now);
        foreach (var effect in effects.End(now, all, out bool _)) ClearMinionUtilityFlaskBuffs(player, minion, effect);
        if (all || !effects.Any && effects.SelfDamage.Pending <= 0) minion.UtilityFlasks = null;
    }

    static int MinionUtilityFlaskChaosDamage(GolemState.Golem minion, double now, double factor)
    {
        if (minion.UtilityFlasks is not { } effects) return 0;
        AccrueUtilityFlaskDamage(effects, minion.Monster.MaxLife, now);
        var damage = effects.SelfDamage;
        double raw = damage.Pending;
        damage.Pending = 0;
        if (!effects.Any) minion.UtilityFlasks = null;
        if (raw <= 0 || factor <= 0) return 0;
        double exact = damage.TakenCarry + raw * factor;
        double whole = Math.Floor(exact);
        damage.TakenCarry = exact - whole;
        return (int)Math.Min(int.MaxValue, whole);
    }

    static void ClearMinionUtilityFlaskBuffs(Player player, GolemState.Golem minion, UtilityFlasks.Active effect)
    {
        player.Area.Buffs.Clear(minion.Id, effect.Flask.BuffRow, player.Id, tag: effect.Buff);
        if (effect.Flask.Extra is { } extra && effect.ExtraBuff is ushort tag)
            player.Area.Buffs.Clear(minion.Id, extra.BuffRow, player.Id, tag: tag);
    }

    static void UpdateMinionFlaskDespairLocked(Player player, GolemState.Golem minion, double now)
    {
        const uint stat = Stat.LocalUniqueFlaskNearbyEnemiesCursedWithLevelXDespairDuringFlaskEffect;
        var effect = minion.UtilityFlasks?.FirstWithLocalStat(stat, effect => effect.Started <= now && now < effect.Ends);
        int level = effect?.LocalStats?.GetValueOrDefault(stat) ?? 0;
        if (level <= 0 || InTown(player))
        {
            ClearMinionFlaskDespairLocked(minion, now);
            return;
        }
        var curse = ItemCurseStats(SkillsFor(player), "Despair", level);
        if (curse.Count == 0) return;
        var body = minion.Monster;
        var at = body.Walk.Position(now);
        int radius = SkillArea.Radius(22, key => key == SkillArea.BaseIncreased
            ? ActorScale.Saturate((long)body.Effects[key] + body.Effects[Stat.CurseAreaOfEffectPlusPct]
                + body.Effects[Stat.CurseAuraSkillAreaOfEffectPlusPct]) : body.Effects[key], spell: true);
        var covered = MinionFlaskDespairTargets.GetOrCreateValue(minion);
        var current = new HashSet<SpawnedMonster>();
        foreach (var (_, enemy) in player.Area.MonstersNear(at, radius))
            if (Dist(at, enemy.Walk.Position(now)) <= radius
                && ApplyCurseDataLocked(player, enemy, 0, "Despair", curse, now, true, minion.Auras, casterId: minion.Id))
                current.Add(enemy);
        foreach (var enemy in covered)
            if (!current.Contains(enemy)) RemoveEmittedHex(enemy, minion.Id, "Despair", now);
        covered.Clear();
        covered.UnionWith(current);
    }

    static void ClearMinionFlaskDespairLocked(GolemState.Golem minion, double now)
    {
        if (!MinionFlaskDespairTargets.TryGetValue(minion, out var covered)) return;
        foreach (var enemy in covered) RemoveEmittedHex(enemy, minion.Id, "Despair", now);
        MinionFlaskDespairTargets.Remove(minion);
    }

    static void ClearMinionFlasksLocked(Player player, GolemState.Golem minion, double now)
    {
        EndMinionRecoveryFlasksLocked(player, minion, _ => true);
        EndMinionUtilityFlasksLocked(player, minion, now, all: true);
        MinionFlaskShieldRegeneration.Remove(minion);
        ClearMinionFlaskDespairLocked(minion, now);
    }
}
