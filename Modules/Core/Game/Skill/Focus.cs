using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FocusEffect = "Focus";
    sealed record FocusState(GameArea Area, ushort Row, double Until, SingleUseCooldownState? Cooldown);
    static readonly RuleTable<Player, FocusState> FocusBuffs = new();
    static readonly IReadOnlyDictionary<uint, int> FocusStats = new Dictionary<uint, int> { [Stat.HasFocus] = 1 };

    internal static bool FocusActive(Player player) => FocusBuffs.TryGetValue(player, out _);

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
        var origin = player.Walk.Position(now);
        ApplyFocusActivationEffectsLocked(player, session, origin, now);
        TriggerFocusHelmetSpells(player, session, aim, now);
        return true;
    }

    static void EndFocusLocked(Player player, FocusState focus, double now)
    {
        FocusBuffs.Remove(player);
        focus.Area.Buffs.Clear(player.Id, focus.Row, player.Id);
        focus.Area.RemoveStatBuff(new(player.Id), focus);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (focus.Cooldown is { Held: true } cooldown) cooldown.Resume(now, cooldown.TotalBaseMilliseconds);
    }

    static void ApplyFocusActivationEffectsLocked(Player player, ProjectileSession session, (int X, int Y) origin, double now)
    {
        var stats = CharacterPlayerStats(player);
        int Get(uint key) => stats.GetValueOrDefault(key);

        int restorePct = Get(Stat.RestoreEnergyShieldAndManaWhenYouFocusPct);
        if (restorePct > 0)
        {
            var leech = LeechOf(player);
            bool manaChanged = false;
            long mana = (long)player.Pools.Mana * restorePct / 100;
            // Soul Catcher's and a Mana Siphoner's "no mana recovery" stop the mana part only.
            if (mana > 0 && !ManaRecoveryBlocked(player, now))
            {
                uint beforeMana = player.PlayerMana;
                player.PlayerMana = RecoveryPool.Advance(beforeMana, (uint)UnreservedMana(player), mana, ref leech.ManaInstantCarry);
                if (player.PlayerMana != beforeMana)
                {
                    manaChanged = true;
                    player.Frames.Area?.Life.Resend(player);
                }
            }
            if (Get(Stat.CannotRecoverEnergyShield) == 0 && Get(Stat.NoEnergyShieldRecovery) == 0)
            {
                long es = (long)player.EnergyShield.Maximum * restorePct / 100;
                if (es > 0)
                {
                    uint beforeEs = player.EnergyShield.Current;
                    player.EnergyShield.Gain((uint)Math.Min(uint.MaxValue, es),
                        EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
                    if (player.EnergyShield.Current != beforeEs) player.Frames.Area?.Life.Resend(player);
                }
            }
            if (manaChanged && player.Frames.Area is null && player.Connection.Connected)
                session.Enqueue(() => SendPlayerMana(player, "Focus ES/Mana recovery"));
        }

        int minionHealPct = Get(Stat.MinionsRecoverPctMaximumLifeWhenYouFocus);
        if (minionHealPct > 0)
            // As other non-leech minion recovery: its restrictions apply and full life ends the minion's leech.
            foreach (var g in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values))
                RecoverMinionLifeLocked(player, g, (long)g.Monster.MaxLife * minionHealPct / 100);

        int shockMs = Get(Stat.ShockNearbyEnemiesForXMsWhenYouFocus);
        bool chillNearby = Get(Stat.ChillNearbyEnemiesWhenYouFocus) != 0;
        if (shockMs > 0 || chillNearby)
        {
            double area = AilmentArea(Get, _ => 0, spell: false);
            foreach (var (_, enemy) in player.Area.MonstersNear(origin, 60))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.EntranceGrace || enemy.Invulnerable
                    || Dist(enemy.Walk.Position(now), origin) > 60) continue;
                int Target(uint name) => enemy.Effects[name];
                if (shockMs > 0)
                {
                    bool unshocked = IsUnshockedLivingEnemy(enemy, now);
                    if (enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock,
                        shockMs / 1000.0, now, Get, Target, area, stated: null, rules: MonsterShockRules(Get)) is { } shock)
                    {
                        InflictedLocked(player, enemy, shock);
                        player.ProjectileRuntime?.GalvanicOnShock(enemy, now);
                        if (unshocked) player.RecentEvents.RecordAmount(ShockedUnshockedEnemy, now);
                    }
                }
                if (chillNearby)
                    InflictedLocked(player, enemy, enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                        2, now, Get, Target, area, stated: 30));
            }
        }

        int selfShockMs = Get(Stat.ShockSelfForXMsWhenYouFocus);
        // The stats above were built before Focus's stat buff reached them: an "immune to ailments while Focused" roll
        // already applies to the shock Focus itself causes.
        if (selfShockMs > 0 && Get(Stat.ImmuneToStatusAilmentsWhileFocused) == 0)
            ApplyPlayerAilmentsLocked(player, now, ailments =>
                ailments.Inflict(PlayerElementalAilments.Kind.Shock, 15, selfShockMs / 1000.0, now, Get, AreaRng(player)), stats);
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
            CooldownUseTicket? ticket = null;
            var actionToken = new TriggeredActionToken();
            var release = PrepareTriggeredPayload(player, session, source.Id, aim, Current, options: new()
            {
                ActionToken = actionToken,
                FrostblinkRecovery = bonus =>
                {
                    if (ticket is { } use) ApplyFrostblinkCooldownRecovery(player, source.Id, use, bonus);
                },
            });
            if (release is null || !TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { },
                    out ticket, null, true, null, source.Id, Current, reserveAttack: false,
                    triggered: true, advanceProjectiles: false) || ticket?.TryExecute(player, gem.Effect) != true) continue;
            bool guardSpell = TriggerGuardSpell(player, gem);
            void EmitFocusAction(Func<Task>? afterSend = null)
            {
                ushort sequence = NextTriggeredActionSequence(player);
                actionToken.Bind(sequence);
                var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
                    sequence: sequence,
                    flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
                PublishTriggeredAction(player, session, action, "0x01ce Focus triggers socketed spell", afterSend);
            }
            AttachSelfAnnouncedCooldown(player, source.Id, ticket, actionToken, callerAnnounces: !guardSpell);
            if (actionToken.WillSelfAnnounce)
            {
                if (!guardSpell) actionToken.FallbackAnnounce = EmitFocusAction;
            }
            else if (!guardSpell)
            {
                ScheduleDeferredNativeCooldownRefresh(player, ticket);
                EmitFocusAction();
            }
            release();
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Focus socketed spell cost"));
            if (!actionToken.WillSelfAnnounce)
                session.Enqueue(() => SendNativeCooldownRefresh(player));
        }
    }
}
