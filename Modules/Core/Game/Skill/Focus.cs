using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FocusEffect = "Focus";
    sealed record FocusState(GameArea Area, ushort Row, double Until, SingleUseCooldownState? Cooldown);
    static readonly RuleTable<Player, FocusState> FocusBuffs = new();
    static readonly IReadOnlyDictionary<uint, int> FocusStats = new Dictionary<uint, int> { [Stat.HasFocus] = 1 };

    // Focus equipment affix stat ids (verified against data/client.db Stats).
    static readonly uint FocusEvasionPctStat = Stat.Of("evasion_rating_+%_during_focus");
    static readonly uint FocusPhysReductionStat = Stat.Of("additional_physical_damage_reduction_%_during_focus");
    static readonly uint FocusEvasionLifeRegenStat = Stat.Of("evasion_rating_%_as_life_regeneration_per_minute_during_focus");
    static readonly uint FocusDoubleDamageStat = Stat.Of("chance_to_deal_double_damage_%_while_focused");
    static readonly uint FocusAttackCastSpeedStat = Stat.Of("attack_and_cast_speed_+%_while_focused");
    static readonly uint FocusAilmentDurationStat = Stat.Of("status_ailments_you_inflict_duration_+%_while_focused");
    static readonly uint FocusAilmentImmuneStat = Stat.Of("immune_to_status_ailments_while_focused");
    static readonly uint FocusLifeLeechStat = Stat.Of("life_leech_from_any_damage_permyriad_while_focused");
    static readonly uint FocusManaBeforeLifeStat = Stat.Of("damage_removed_from_mana_before_life_%_while_focused");
    static readonly uint FocusVaalPactStat = Stat.Of("gain_vaal_pact_while_focused");
    static readonly uint FocusNoManaCostStat = Stat.Of("skills_cost_no_mana_while_focused");
    static readonly uint FocusMaxFortificationStat = Stat.Of("max_fortification_while_focused_+1_per_5");
    static readonly uint FocusRestoreEsManaStat = Stat.Of("restore_energy_shield_and_mana_when_you_focus_%");
    static readonly uint FocusMinionsRecoverLifeStat = Stat.Of("minions_recover_%_maximum_life_when_you_focus");
    static readonly uint FocusShockNearbyMsStat = Stat.Of("shock_nearby_enemies_for_x_ms_when_you_focus");
    static readonly uint FocusChillNearbyStat = Stat.Of("chill_nearby_enemies_when_you_focus");
    static readonly uint FocusShockSelfMsStat = Stat.Of("shock_self_for_x_ms_when_you_focus");
    static readonly uint FocusTargetLifeLeechStat = Stat.Of("life_leech_from_any_damage_permyriad");
    static readonly uint FocusTargetManaBeforeLifeStat = Stat.Of("base_damage_removed_from_mana_before_life_%");
    static readonly uint FocusTargetMaxFortificationStat = Stat.Of("maximum_fortification");
    static readonly uint FocusTargetAvoidBleedStat = Stat.Of("avoid_bleed_%");
    static readonly uint FocusTargetAvoidPoisonStat = Stat.Of("avoid_poison_%");

    // Hot-path safe: returns immediately when Focus is not active.
    static void AddFocusAffixStats(Player player, Dictionary<uint, int> stats)
    {
        if (!FocusBuffs.TryGetValue(player, out var focus) || AreaTime(player) >= focus.Until) return;
        void Add(uint target, long delta)
        {
            if (target == 0 || delta == 0) return;
            stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + delta);
        }
        Add(Stat.EvasionRatingPlusPct, stats.GetValueOrDefault(FocusEvasionPctStat));
        Add(Stat.BaseAdditionalPhysicalDamageReductionPct, stats.GetValueOrDefault(FocusPhysReductionStat));
        if (stats.GetValueOrDefault(FocusEvasionLifeRegenStat) is int evRegenPct and > 0)
            Add(Stat.BaseLifeRegenerationRatePerMinute, (long)player.Pools.Evasion * evRegenPct / 100);
        Add(Stat.ChanceToDealDoubleDamagePct, stats.GetValueOrDefault(FocusDoubleDamageStat));
        if (stats.GetValueOrDefault(FocusAttackCastSpeedStat) is int speed and not 0)
        {
            Add(Stat.AttackSpeedPlusPct, speed);
            Add(Stat.BaseCastSpeedPlusPct, speed);
        }
        Add(Stat.BaseAllAilmentDurationPlusPct, stats.GetValueOrDefault(FocusAilmentDurationStat));
        if (stats.GetValueOrDefault(FocusAilmentImmuneStat) != 0)
        {
            Add(Stat.AvoidAllElementalStatusPct, 100);
            Add(Stat.AvoidIgnitePct, 100);
            Add(Stat.AvoidChillPct, 100);
            Add(Stat.AvoidFreezePct, 100);
            Add(Stat.AvoidShockPct, 100);
            Add(FocusTargetAvoidBleedStat, 100);
            Add(FocusTargetAvoidPoisonStat, 100);
        }
        Add(FocusTargetLifeLeechStat, stats.GetValueOrDefault(FocusLifeLeechStat));
        Add(FocusTargetManaBeforeLifeStat, stats.GetValueOrDefault(FocusManaBeforeLifeStat));
        if (stats.GetValueOrDefault(FocusVaalPactStat) != 0) stats[Stat.KeystoneVaalPact] = 1;
        if (stats.GetValueOrDefault(FocusNoManaCostStat) != 0) stats[Stat.NoManaCost] = 1;
        if (stats.GetValueOrDefault(FocusMaxFortificationStat) is int fort and > 0)
            Add(FocusTargetMaxFortificationStat, fort / 5);
    }

    static GemSupports.Applied? FocusTriggerSupport(SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.SkillTriggeredWhenYouFocusChancePct) <= 0 ? null
            : gem.Supports.FirstOrDefault(s => s.Effect.Id == "SupportTriggerSpellFromHelmet");

    static bool StartFocus(Player player, ushort skill, (int X, int Y) aim)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (player.Closed || player.LeavingArea || player.Paused || player.PendingTransfer is not null
            || player.PlayerLife == 0 || InTown(player) || FocusBuffs.TryGetValue(player, out _)
            || CurrentPlayerSkillSourceLocked(player, skill) is not { Active: true, WornGrant: { EffectId: FocusEffect } grant })
            return false;
        var gem = SupportedSkill(player, skill);
        double duration = gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        ushort buffRow = BuffRows.Find("focus");
        if (!gem.RequirementsMet || duration <= 0 || buffRow == 0) return false;
        double now = AreaTime(player);
        var cooldown = SingleUseState(player, grant.Effect, skill);
        if (cooldown is { FullyRecovered: false }) cooldown.Hold(cooldown.TotalBaseMilliseconds);
        var focus = new FocusState(player.Area, buffRow, now + duration, cooldown);
        FocusBuffs.AddOrUpdate(player, focus);
        focus.Area.Buffs.Set(player.Id, BuffRows.Spec(buffRow, player.Id, FocusStats, duration) with { SourceSkill = skill });
        focus.Area.SetStatBuff(new(player.Id), focus, FocusStats);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        var session = ProjectilesFor(player);
        ApplyOnFocusAffixesLocked(player, session, now);
        TriggerFocusHelmetSpells(player, session, aim, now);
        return true;
    }

    static void ApplyOnFocusAffixesLocked(Player player, ProjectileSession session, double now)
    {
        var stats = PlayerStatValues(player);
        int Get(uint key) => stats.GetValueOrDefault(key);

        if (Get(FocusRestoreEsManaStat) is int restorePct and > 0)
        {
            bool changed = false;
            if (Get(Stat.CannotRecoverEnergyShield) == 0 && player.EnergyShield.Maximum > 0)
            {
                uint gainEs = (uint)Math.Clamp((long)player.EnergyShield.Maximum * restorePct / 100, 0, uint.MaxValue);
                if (gainEs > 0)
                {
                    uint beforeEs = player.EnergyShield.Current;
                    player.EnergyShield.Recover(gainEs);
                    if (player.EnergyShield.Current != beforeEs) changed = true;
                }
            }
            if (player.Pools.Mana > 0)
            {
                uint gainMana = (uint)Math.Clamp((long)player.Pools.Mana * restorePct / 100, 0, uint.MaxValue);
                uint nextMana = (uint)Math.Min(player.Pools.Mana, (long)player.PlayerMana + gainMana);
                if (nextMana != player.PlayerMana) { player.PlayerMana = nextMana; changed = true; }
            }
            if (changed)
            {
                player.Frames.Area?.Life.Changed(player);
                if (player.Frames.Area is null && player.Connection.Connected)
                    session.Enqueue(() => SendPlayerMana(player, "Focus ES/Mana recovery"));
            }
        }

        if (Get(FocusMinionsRecoverLifeStat) is int minionPct and > 0)
        {
            foreach (var minion in player.Minions.All)
                if (OwnedFighter(player, minion.Id) is { } fighter)
                    RecoverMinionLifeLocked(player, fighter, (long)fighter.Monster.MaxLife * minionPct / 100);
        }

        int shockMs = Get(FocusShockNearbyMsStat);
        bool chillNearby = Get(FocusChillNearbyStat) != 0;
        if (shockMs > 0 || chillNearby)
        {
            var origin = player.Walk.Position(now);
            const int radius = 60;
            double area = AilmentArea(Get, _ => 0, spell: false);
            foreach (var (_, monster) in player.Area.MonstersNear(origin, radius))
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.EntranceGrace || monster.Invulnerable) continue;
                if (Dist(monster.Walk.Position(now), origin) > radius) continue;
                int Target(uint key) => monster.Effects[key];
                if (shockMs > 0)
                {
                    bool unshocked = IsUnshockedLivingEnemy(monster, now);
                    if (monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, shockMs / 1000d, now,
                        Get, Target, area, stated: 15, rules: MonsterShockRules(Get)) is { } shock)
                    {
                        InflictedLocked(player, monster, shock);
                        player.ProjectileRuntime?.GalvanicOnShock(monster, now);
                        if (unshocked) player.RecentEvents.RecordAmount(ShockedUnshockedEnemy, now);
                    }
                }
                if (chillNearby)
                {
                    if (monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, now,
                        Get, Target, area, stated: 10) is { } chill)
                        InflictedLocked(player, monster, chill);
                }
            }
        }

        if (Get(FocusShockSelfMsStat) is int selfShockMs and > 0)
        {
            ApplyPlayerAilmentsLocked(player, now, ailments =>
                ailments.Inflict(PlayerElementalAilments.Kind.Shock, 15, selfShockMs / 1000d, now, Get, AreaRng(player)));
        }
    }

    static void EndFocusLocked(Player player, FocusState focus, double now)
    {
        FocusBuffs.Remove(player);
        focus.Area.Buffs.Clear(player.Id, focus.Row, player.Id);
        focus.Area.RemoveStatBuff(new(player.Id), focus);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (focus.Cooldown is { Held: true } cooldown) cooldown.Resume(now, cooldown.TotalBaseMilliseconds);
    }

    static void TriggerFocusHelmetSpells(Player player, ProjectileSession session, (int X, int Y) aim, double now)
    {
        var helmet = ItemsOf(player).Items(PlayerInventories.Helmet).FirstOrDefault();
        if (!session.Active || helmet is null || IsInactive(player, helmet.Id)) return;
        var origin = player.Walk.Position(now);
        if (aim == origin && PlacedSpellTarget(player, origin, 60, now).Value is { } enemy)
            aim = enemy.Walk.Position(now);
        var epoch = player.ProjectileEpoch;
        foreach (var source in PlayerSkillSourcesLocked(player)
            .Where(s => s.Active && s.Identity.Host == helmet.Id && s.SourceGem is not null)
            .OrderBy(s => s.Identity.Socket))
        {
            var gem = SupportedSkill(player, source.Id);
            if (FocusTriggerSupport(gem) is null || !TriggeredSpellExecutable(player, source.Id, gem)
                || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || CooldownForSkill(player, source.Id) is not { } cooldown) continue;

            bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && session.Active
                && !player.Paused && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
                && SameTriggerSource(gem, SupportedSkill(player, source.Id));
            var release = PrepareTriggeredPayload(player, session, source.Id, aim, Current);
            if (release is null || !TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { },
                    out var ticket, null, true, null, source.Id, Current, reserveAttack: false,
                    triggered: true, advanceProjectiles: false) || ticket?.TryExecute(player, gem.Effect) != true) continue;
            ticket.CommitNativeUse(player, source.Id);
            if (!TriggerGuardSpell(player, gem))
            {
                var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
                    sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                    flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
                session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Focus triggers socketed spell"));
            }
            release();
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Focus socketed spell cost"));
        }
        session.Enqueue(() => SendNativeCooldownRefresh(player));
    }
}
