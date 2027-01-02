using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class DamageTakenTriggers(int epoch, object? rules)
    {
        public readonly int Epoch = epoch;
        public readonly object? Rules = rules;
        public readonly Dictionary<ushort, TriggerCounter> Counters = [];
        public readonly Dictionary<int, double> ImposedReadyAt = [];
        public readonly Queue<(ushort Skill, TriggerCounter Counter, (int X, int Y) Aim, double At, uint Target)> Pending = [];
        public int ReleaseDepth;
    }
    sealed class TriggerCounter(SupportedGem gem)
    {
        public readonly SupportedGem Gem = gem;
        public long Damage;
        public double ReadyAt;
        public bool Pending;
    }
    enum IncomingTriggerKind { DamageTaken, Stunned, WardBreak }

    const string DamageTakenTriggerSupport = "SupportCastWhenDamageTaken";
    static readonly string[] CwdtTriggerThresholdInputs = ["base_threshold", "threshold_mod_pct"];

    static readonly Store<Player, DamageTakenTriggers> DamageTriggers = new();
    static readonly Store<Player, DamageTakenTriggers> StunTriggers = new();
    static readonly Store<Player, DamageTakenTriggers> WardBreakTriggers = new();

    static Store<Player, DamageTakenTriggers> IncomingTriggerStore(IncomingTriggerKind kind) => kind switch
    {
        IncomingTriggerKind.Stunned => StunTriggers,
        IncomingTriggerKind.WardBreak => WardBreakTriggers,
        _ => DamageTriggers,
    };

    public static bool IncomingHitTriggersPending(Player player) =>
        (DamageTriggers.TryGetValue(player, out var damage) && damage.Pending.Count != 0)
        || (StunTriggers.TryGetValue(player, out var stun) && stun.Pending.Count != 0)
        || (WardBreakTriggers.TryGetValue(player, out var ward) && ward.Pending.Count != 0);

    static void ClearIncomingHitTriggers(Player player)
    {
        DamageTriggers.Remove(player);
        StunTriggers.Remove(player);
        WardBreakTriggers.Remove(player);
    }

    static GemSupports.Applied? IncomingTriggerSupport(SupportedGem gem, IncomingTriggerKind kind) =>
        gem.Supports.FirstOrDefault(s => kind switch
        {
            IncomingTriggerKind.Stunned => SupportHas(s, Stat.CastOnStunnedPct),
            IncomingTriggerKind.WardBreak => s.Effect.Id == "SupportCastOnWardBreak"
                || (!gem.Granted && SupportHas(s, Stat.TriggerOnWardBreakPctChance)),
            _ => s.Effect.Id == DamageTakenTriggerSupport,
        });

    // ActiveSkillType row indices from client.db (ActiveSkillType.dat).
    const int ActiveSkillTypeTriggerable = 31;
    const int ActiveSkillTypeTriggered = 36;
    const int ActiveSkillTypeChannel = 47;
    const int ActiveSkillTypeInbuiltTrigger = 49;
    const int ActiveSkillTypeDisallowTriggerSupports = 122;

    /// <summary>Whether client.db tags this GrantedEffect's active skill with Triggered (36) or InbuiltTrigger (49).</summary>
    internal static bool HasInbuiltTriggerType(int effect) =>
        effect >= 0 && Supports.Of(effect) is { } skill
            && (skill.Types.Contains(ActiveSkillTypeTriggered) || skill.Types.Contains(ActiveSkillTypeInbuiltTrigger));

    /// <summary>Whether client.db allows this skill to be triggered by a trigger support (Triggerable=31, not DisallowTriggerSupports=122).</summary>
    internal static bool IsTriggerableByData(int effect) =>
        effect >= 0 && Supports.Of(effect) is { } skill
            && skill.Types.Contains(ActiveSkillTypeTriggerable)
            && !skill.Types.Contains(ActiveSkillTypeDisallowTriggerSupports);

    public static string? TriggerOnlyReason(SupportedGem gem) => TriggerOnlyReason(null, gem);

    public static string? TriggerOnlyReason(Player? player, SupportedGem gem)
    {
        // Specific reasons for active trigger supports and item rules whose wording is surfaced to players and tests.
        if ((gem.Granted && gem.Stats.GetValueOrDefault(Stat.TriggerOnWardBreakPctChance) > 0)
            || gem.Supports.Any(s => SupportHas(s, Stat.TriggerOnWardBreakPctChance)))
            return "this spell can only trigger when Ward breaks";
        if (gem.Supports.Any(s => s.Effect.Id == DamageTakenTriggerSupport))
            return "this skill can only trigger when damage is taken";
        if (gem.Supports.Any(s => SupportHas(s, Stat.CastOnStunnedPct)))
            return "this skill can only trigger when stunned";
        if (gem.Supports.Any(s => SupportHas(s, Stat.CastOnDeathPct)))
            return "this skill can only trigger when you die";
        if (GolemStat(gem.Stats, Stat.CastSpellOnLinkedMeleeKill) != 0)
            return "this skill can only trigger on a linked melee attack's kill";
        if (GolemStat(gem.Stats, Stat.UniqueCosprisMaliceColdSpellsTriggered) != 0)
            return "this skill can only trigger on a melee critical strike with the item it is socketed in";
        if (CooldownTriggerSupport(gem) is { } timed)
            return timed.Effect.Id == AutoexertionSupport
                ? "this warcry can only be triggered by Autoexertion" : "this spell can only be triggered by Automation";
        if (ItemEffectRules.Enabled && gem.WornGrant is { } grant && ItemEffectRules.MarkFamily(grant.EffectId) is not null)
            return "this mark is triggered by the granting item";
        if (EffectRules.Enabled && gem.WornGrant is { } worn && EffectRules.CarrierRuleFor(player, SkillCarrier, key => GolemStat(gem.Stats, key), worn.EffectId))
            return "this skill is triggered by its item";
        var itemRules = ItemEffectRules.Enabled ? (player is not null ? ItemEffectRules.For(player) : ItemEffectRules.Current) : null;
        if (itemRules is not null && gem.Supports.Any(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)
            && itemRules.TriggersOnBlock(s.Stats)))
            return "this socketed spell triggers when you block";

        // Data-driven trigger eligibility from client.db (ActiveSkillTypes Triggered=36 / InbuiltTrigger=49,
        // support AddedActiveSkillTypes Triggered=36, and spell_uncastable_if_triggerable / attack_unusable_if_triggerable).
        if (HasInbuiltTriggerType(gem.Effect))
            return "this skill triggers automatically; manual use is unavailable";
        if (GolemStat(gem.Stats, Stat.SpellUncastableIfTriggerable) != 0
            || GolemStat(gem.Stats, Stat.AttackUnusableIfTriggerable) != 0
            || gem.Supports.Any(s => s.Effect.Added.Contains(ActiveSkillTypeTriggered)))
            return "this skill can only be triggered; manual use is unavailable";

        // Remaining item/unique grants whose client.db ActiveSkill row is shared with a manually-cast skill.
        if (gem.WornGrant is { } wornGrant)
        {
            if (wornGrant.EffectId == JunBloodRageEffect)
                return "the granting item triggers Blood Rage when you kill an enemy";
            if (wornGrant.EffectId == JorrhastAnimateWeaponEffect)
                return "the granting item triggers Animate Weapon when you kill an enemy";
            if (IsJudgementPayload(wornGrant.EffectId))
                return "this spell is triggered by Queen's Demand";
            if (IsMoonbenderWarp(wornGrant))
                return "Lightning Warp can only trigger on a hit with the granting weapon";
            if (IsConsecrateGrant(wornGrant))
                return "Consecrate triggers on a critical hit against an enemy";
            if (IsQueensHungerOffering(wornGrant))
                return "this offering is triggered by The Queen's Hunger";
        }
        if (gem.Granted && gem.Stats.GetValueOrDefault(Stat.CastOnElementalSpellUsePct) > 0)
            return "this spell can only trigger when you cast an elemental spell";
        if (GolemStat(gem.Stats, Stat.CastOnLoseCatsStealth) != 0)
            return "this skill can only trigger when Cat's Stealth is lost";
        if (gem.Stats.GetValueOrDefault(Stat.SpellslingerTriggerOnWandAttackPct) > 0)
            return "this spell can only trigger when Spellslinger fires it";
        if (gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) > 0)
            return "this skill can only trigger after spending Mana on another bow attack";
        if (GolemStat(gem.Stats, Stat.CastSpellOnLinkedAttackCrit) != 0)
            return "this skill can only trigger on a linked attack critical strike";
        if (GolemStat(gem.Stats, Stat.TriggerOnTriggerLinkTargetHit) != 0)
            return "this skill can only trigger on an Intuitive Link target's hit";
        if (GolemStat(gem.Stats, Stat.CastSpellWhileLinkedSkillChannelling) != 0)
            return "this skill can only trigger while a linked skill is channelled";
        if (gem.Stats.GetValueOrDefault(CrucibleChannelSpell) != 0)
            return "this spell triggers when you channel Blade Flurry or Charged Dash";
        if (GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) != 0)
            return "this warcry can only trigger when you lose an Endurance Charge";
        if (FocusTriggerSupport(gem) is not null)
            return "this spell can only trigger when you Focus";
        if (IsSocketedFlameDashPayload(gem))
            return "this Flame Dash triggers on use of a skill socketed in its weapon";
        if (SocketedKillSupport(gem) is not null)
            return "this skill can only trigger on a kill";
        if (gem.Stats.GetValueOrDefault(Stat.SpellIsTriggeredOnHit) != 0)
            return "this spell can only trigger on a hit with its granting item";
        return null;
    }
    static bool SameTriggerSource(SupportedGem a, SupportedGem b) => a.Effect == b.Effect && a.Level == b.Level
        && a.WornGrant == b.WornGrant && a.Quality == b.Quality && a.Host == b.Host && a.Group == b.Group && (a.SourceGem is null ? b.SourceGem is null
            : b.SourceGem is not null && ReferenceEquals(PlayerInventories.GemIdentity(a.SourceGem), PlayerInventories.GemIdentity(b.SourceGem)))
        && a.Supports.Select(s => s.Gem).SequenceEqual(b.Supports.Select(s => s.Gem));

    // Every payload must resolve through one shared capability registry; trigger sources keep no payload lists.
    static bool TriggeredSpellExecutable(Player player, ushort id, SupportedGem gem) =>
        TriggerPayloadExecutable(player, id, gem, TriggerSourceFamily.Spell);

    // Called only by accepted hit damage, before Ward/ES/Mana absorb it. DoT and costs never enter this hook.
    public static void RecordDamageTakenTriggers(Player player, int damage, double at) =>
        RecordIncomingHitTriggers(player, damage, at, IncomingTriggerKind.DamageTaken);

    public static void RecordWardBreakTriggers(Player player, double at, uint attacker = 0) =>
        RecordIncomingHitTriggers(player, 0, at, IncomingTriggerKind.WardBreak, attacker);

    static void RecordIncomingHitTriggers(Player player, int damage, double at, bool stunned, uint attacker = 0) =>
        RecordIncomingHitTriggers(player, damage, at, stunned ? IncomingTriggerKind.Stunned : IncomingTriggerKind.DamageTaken, attacker);

    static void RecordIncomingHitTriggers(Player player, int damage, double at, IncomingTriggerKind kind, uint attacker = 0)
    {
        var triggers = IncomingTriggerStore(kind);
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0) { triggers.Remove(player); return; }
        if (player.Paused || (kind == IncomingTriggerKind.DamageTaken && damage <= 0) || InTown(player)) return;
        if (!triggers.TryGetValue(player, out var state) || state.Epoch != player.ProjectileEpoch
            || !ReferenceEquals(state.Rules, CombatLifetime))
        {
            triggers.Remove(player);
            triggers.Add(player, state = new(player.ProjectileEpoch, CombatLifetime));
        }
        var live = new HashSet<ushort>();
        ((int X, int Y) At, uint Target)? source = null;
        foreach (var skill in GemSkillEffects(player)) // native equipment/socket order
        {
            var gem = SupportedSkill(player, skill.Id);
            var support = IncomingTriggerSupport(gem, kind);
            if (support is null || !TriggeredSpellExecutable(player, skill.Id, gem)
                || GemSkillInstanceDisabled(player, gem.Effect, skill.Id, triggered: true) is not null) continue;
            live.Add(skill.Id);
            if (!state.Counters.TryGetValue(skill.Id, out var counter) || !SameTriggerSource(counter.Gem, gem))
                state.Counters[skill.Id] = counter = new(gem);
            if (TriggerGuardSpell(player, gem) && !GuardAvailableForTrigger(player, at)) continue;
            bool isolatedDamageTaken = kind == IncomingTriggerKind.DamageTaken
                && TriggeredSpellCooldownMilliseconds(player, skill.Id, gem, 0) <= 0;
            if (counter.Pending || at < counter.ReadyAt
                || !TriggerCooldownReadyLocked(player, gem.Effect, gem.Level, at, sharedLinkedReady: !isolatedDamageTaken)) continue;
            if (kind == IncomingTriggerKind.DamageTaken
                && at < state.ImposedReadyAt.GetValueOrDefault(CanonicalTriggerCooldownKey(player, gem.Effect, gem.Level))) continue;
            if (kind == IncomingTriggerKind.Stunned)
            {
                if (!RandomRolls.Chance(gem.Stats.GetValueOrDefault(Stat.CastOnStunnedPct), 100, player.IncomingHitRandom)) continue;
            }
            else if (kind == IncomingTriggerKind.WardBreak)
            {
                if (!RandomRolls.Chance(gem.Stats.GetValueOrDefault(Stat.TriggerOnWardBreakPctChance), 100, player.IncomingHitRandom)) continue;
            }
            else
            {
                int baseThreshold = gem.Stats.GetValueOrDefault(Stat.CastOnDamageTakenThreshold);
                if (baseThreshold <= 0) continue;
                int modPct = gem.Stats.GetValueOrDefault(Stat.CastWhenDamageTakenTriggerThresholdPlusPct);
                int threshold = (int)Math.Clamp((long)baseThreshold * Math.Max(0L, 100L + modPct) / 100, 1, int.MaxValue);
                if (Quantities.HasOverrides)
                    threshold = (int)Math.Clamp(Quantities.Of("cwdt_trigger_threshold", threshold,
                        CwdtTriggerThresholdInputs, [baseThreshold, modPct], LeagueFor(player)), 1, int.MaxValue);
                counter.Damage += damage;
                if (counter.Damage < threshold) continue;
            }
            if (state.Pending.Count >= 128) continue;
            counter.Damage = 0; counter.Pending = true;
            if (source is null)
            {
                // Target the hit that crossed this spell's threshold, caused the stun, or broke Ward.
                if (attacker != 0 && player.Area.Monsters.TryGetValue(attacker, out var enemy))
                    source = (enemy.Walk.Position(at), attacker);
                else
                {
                    var origin = player.Walk.Position(at);
                    var aim = player.Area.Monsters.Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0 && !e.Value.NonTargetable)
                        .OrderBy(e => Dist(origin, e.Value.Walk.Position(at))).ThenBy(e => e.Key)
                        .Select(e => e.Value.Walk.Position(at)).FirstOrDefault((origin.X + 20, origin.Y));
                    source = (aim, 0);
                }
            }
            state.Pending.Enqueue((skill.Id, counter, source.Value.At, at, source.Value.Target));
        }
        foreach (var id in state.Counters.Keys.Where(id => !live.Contains(id)).ToArray()) state.Counters.Remove(id);
    }

    public static void ReleaseDamageTakenTriggers(Player player, ProjectileSession session)
    {
        ReleaseIncomingHitTriggers(player, session, IncomingTriggerKind.DamageTaken);
        ReleaseIncomingHitTriggers(player, session, IncomingTriggerKind.Stunned);
        ReleaseIncomingHitTriggers(player, session, IncomingTriggerKind.WardBreak);
    }

    const int MaxIncomingTriggersPerPass = 32;

    static void ReleaseIncomingHitTriggers(Player player, ProjectileSession session, IncomingTriggerKind kind)
    {
        var triggers = IncomingTriggerStore(kind);
        if (!triggers.TryGetValue(player, out var state)) return;
        if (!CurrentGameRules || !ReferenceEquals(state.Rules, CombatLifetime) || state.Epoch != player.ProjectileEpoch
            || player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0)
        { triggers.Remove(player); return; }
        if (player.Paused || state.ReleaseDepth > 0) return;
        state.ReleaseDepth++;
        string label = kind switch
        {
            IncomingTriggerKind.Stunned => "Cast when Stunned",
            IncomingTriggerKind.WardBreak => "Cast on Ward Break",
            _ => "CWDT",
        };
        try
        {
            int dispatched = 0;
            while (dispatched < MaxIncomingTriggersPerPass && state.Pending.TryDequeue(out var request))
            {
                ushort skillId = request.Skill;
                var counter = request.Counter; counter.Pending = false;
                var gem = SupportedSkill(player, request.Skill);
                double now = Math.Max(request.At, AreaTime(player));
                bool isolatedDamageTaken = kind == IncomingTriggerKind.DamageTaken
                    && TriggeredSpellCooldownMilliseconds(player, skillId, gem, 0) <= 0;
                if (!TriggerCooldownReadyLocked(player, gem.Effect, gem.Level, now, sharedLinkedReady: !isolatedDamageTaken)) continue;
                if (!state.Counters.TryGetValue(request.Skill, out var current) || !ReferenceEquals(current, counter)
                    || !SameTriggerSource(counter.Gem, gem)
                    || GemSkillInstanceDisabled(player, gem.Effect, request.Skill, triggered: true) is not null
                    || !TriggerPayloadExecutable(player, request.Skill, gem, TriggerSourceFamily.Spell)) continue;
                var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == request.Skill);
                if (skill.Name is null) continue;
                var support = IncomingTriggerSupport(gem, kind);
                if (support is null) continue;
                bool Current() => state.Epoch == player.ProjectileEpoch && CurrentGameRules
                    && ReferenceEquals(state.Rules, CombatLifetime) && session.Active && !player.Paused
                    && player.PlayerLife > 0 && !player.LeavingArea && player.PendingTransfer is null
                    && SameTriggerSource(gem, SupportedSkill(player, skillId));
                double readyAt = now;
                bool released = DamageTakenNaturalCooldown(player, kind, skillId, gem, support) is { } cooldown
                    ? TryReleaseDamageTakenNaturalPayload(player, session, skillId, gem, cooldown, request.Aim, Current, now, request.Target)
                    : TryReleaseAutomaticPayload(player, session, skillId, gem, support, request.Aim, Current, now,
                        label, out readyAt, request.Target,
                        imposed: kind == IncomingTriggerKind.DamageTaken ? state.ImposedReadyAt : null);
                if (released)
                {
                    counter.ReadyAt = readyAt;
                    dispatched++;
                }
            }
            if (dispatched >= MaxIncomingTriggersPerPass)
                while (state.Pending.TryDequeue(out var dropped)) dropped.Counter.Pending = false;
        }
        finally { state.ReleaseDepth--; }
    }

    public static void ReleaseDeathTriggers(Player player)
    {
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.Paused || player.PlayerLife != 0 || InTown(player))
                return;
            var session = ProjectilesFor(player);
            if (!session.Active) return;
            int deathEpoch = player.DeathNotificationEpoch;
            int projectileEpoch = player.ProjectileEpoch;
            var rules = CombatLifetime;
            double now = AreaTime(player);
            ((int X, int Y) Aim, uint Target)? resolved = null;

            foreach (var skill in GemSkillEffects(player))
            {
                var gem = SupportedSkill(player, skill.Id);
                GemSupports.Applied? support = null;
                foreach (var candidate in gem.Supports)
                    if (SupportHas(candidate, Stat.CastOnDeathPct)) { support = candidate; break; }
                if (support is null || !TriggeredSpellExecutable(player, skill.Id, gem)
                    || GemSkillInstanceDisabled(player, gem.Effect, skill.Id, triggered: true) is not null)
                    continue;
                if (!RandomRolls.Chance(gem.Stats.GetValueOrDefault(Stat.CastOnDeathPct), 100, player.IncomingHitRandom))
                    continue;
                if (resolved is null)
                {
                    var origin = player.Walk.Position(now);
                    var aim = (origin.X + 20, origin.Y);
                    uint target = 0;
                    int bestDist = int.MaxValue;
                    foreach (var entry in player.Area.Monsters)
                    {
                        var monster = entry.Value;
                        if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.NonTargetable) continue;
                        var pos = monster.Walk.Position(now);
                        int dist = (int)Dist(origin, pos);
                        if (dist < bestDist || dist == bestDist && entry.Key < target)
                        {
                            bestDist = dist;
                            target = entry.Key;
                            aim = pos;
                        }
                    }
                    resolved = (aim, target);
                }
                bool Current() => projectileEpoch == player.ProjectileEpoch && deathEpoch == player.DeathNotificationEpoch
                    && CurrentGameRules && ReferenceEquals(rules, CombatLifetime) && session.Active && !player.Paused
                    && player.PlayerLife == 0 && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
                    && SameTriggerSource(gem, SupportedSkill(player, skill.Id));
                TryReleaseAutomaticPayload(player, session, skill.Id, gem, support, resolved.Value.Aim, Current, now,
                    "Cast on Death", out _, resolved.Value.Target, allowDead: true);
            }
        }
    }

    // CWDT adds a cooldown only where the spell has a shorter one. Guards already manage their shared uses.
    static SingleUseCooldown? DamageTakenNaturalCooldown(Player player, IncomingTriggerKind kind, ushort skill,
        SupportedGem gem, GemSupports.Applied support) =>
        kind == IncomingTriggerKind.DamageTaken && !TriggerGuardSpell(player, gem)
        && CooldownForSkill(player, skill) is { } cooldown
        && cooldown.BaseMilliseconds >= SkillsFor(player).CooldownMs(support.Gem.Effect, support.Gem.Level) ? cooldown : null;

    static bool TryReleaseDamageTakenNaturalPayload(Player player, ProjectileSession session, ushort skillId, SupportedGem gem,
        SingleUseCooldown cooldown, (int X, int Y) aim, Func<bool> current, double now, uint target)
    {
        if (!current()) return false;
        CooldownUseTicket? ticket = null;
        var release = PrepareTriggeredPayload(player, session, skillId, aim, current, triggerTarget: target, options: new()
        {
            FrostblinkRecovery = bonus =>
            {
                if (ticket is { } use) ApplyFrostblinkCooldownRecovery(player, skillId, use, bonus);
            },
        });
        if (release is null || !TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { },
                out ticket, null, true, null, skillId, current, reserveAttack: false, triggered: true,
                advanceProjectiles: false, cooldownAt: now) || ticket?.TryExecute(player, gem.Effect) != true) return false;
        ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
        release();
        if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
            session.Enqueue(() => SendSkillCost(player, paid.Life, "CWDT cost"));
        session.Enqueue(() => SendNativeCooldownRefresh(player));
        return true;
    }

    static bool TryReleaseAutomaticPayload(Player player, ProjectileSession session, ushort skillId, SupportedGem gem,
        GemSupports.Applied? support, (int X, int Y) aim, Func<bool> current, double now, string label, out double readyAt,
        uint triggerTarget = 0, bool allowDead = false, Dictionary<int, double>? imposed = null,
        TriggerSourceFamily family = TriggerSourceFamily.Spell)
    {
        readyAt = 0;
        int triggerKey = CanonicalTriggerCooldownKey(player, gem.Effect, gem.Level);
        bool isolatedImposed = imposed is not null && TriggeredSpellCooldownMilliseconds(player, skillId, gem, 0) <= 0;
        if (!current() || !TriggerCooldownReadyLocked(player, gem.Effect, gem.Level, now, sharedLinkedReady: !isolatedImposed)
            || imposed is not null && now < imposed.GetValueOrDefault(triggerKey)) return false;
        double rate = 0;
        int milliseconds = 0;
        bool reset = false;
        double ledgerReadyAt = 0;
        void StoreReadyAt(double value)
        {
            ledgerReadyAt = value;
            // A support-imposed cooldown belongs to CwDT copies. Intrinsic spell cooldowns remain shared.
            if (isolatedImposed) imposed![triggerKey] = value;
            else LinkedTriggersOf(player).ReadyAt[triggerKey] = value;
        }
        var release = PrepareTriggeredPayload(player, session, skillId, aim, current, triggerTarget: triggerTarget,
            allowDead: allowDead, family: family,
            options: new()
            {
                FrostblinkRecovery = bonus =>
                    StoreReadyAt(TriggeredReadyAt(now, milliseconds, rate, reset, bonus)),
            });
        if (release is null || !PayMana(player, skillId, out uint mana, out uint life, 100, triggered: true, allowDead: allowDead)) return false;
        var playerStats = CharacterPlayerStats(player);
        milliseconds = TriggeredSpellCooldownMilliseconds(player, skillId, gem,
            support is { } trigger ? SkillsFor(player).CooldownMs(trigger.Gem.Effect, trigger.Gem.Level) : 0);
        rate = TriggerCooldownRate(player, playerStats, gem);
        reset = milliseconds > 0 && support?.Effect.Id == DamageTakenTriggerSupport
            && CooldownResetTriggered(player, gem.Effect, skillId, AreaRng(player));
        StoreReadyAt(TriggeredReadyAt(now, milliseconds, rate, reset, 0));
        release();
        readyAt = ledgerReadyAt;
        if (mana > 0 || life > 0) session.Enqueue(() => SendSkillCost(player, life, label + " cost"));
        return true;
    }

    static int TriggeredSpellCastTimeCooldown(Player player, ushort skillId, SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.SpellCastTimeAddedToCooldownIfTriggered) == 0 ? 0
            : SpellTimingFor(player, gem.Effect, skillId)?.DurationMilliseconds ?? SkillsFor(player).CastTimeMs(gem.Effect);

    static int TriggeredSpellCooldownMilliseconds(Player player, ushort skillId, SupportedGem gem, int triggerMilliseconds)
    {
        var skills = SkillsFor(player);
        long spellMilliseconds = (long)skills.CooldownMs(gem.Effect, gem.Level)
            + gem.Stats.GetValueOrDefault(Stat.ProjectileSpellCooldownModifierMs);
        long milliseconds = Math.Max(spellMilliseconds, triggerMilliseconds)
            + TriggeredSpellCastTimeCooldown(player, skillId, gem);
        return ActorScale.Saturate(milliseconds);
    }

    // The less cooldown recovery the map and an Ultimatum put on every cooldown.
    internal static double AreaCooldownRateFactor(Player player, IReadOnlyDictionary<uint, int> playerStats) =>
        MapCooldownRateFactor(player)
            * Math.Max(0, 1 + GolemStat(playerStats, Stat.UltimatumCooldownSpeedPlusPctFinal) / 100.0);

    // A trigger's own cooldown recovers with the player's cooldown recovery and what the trigger adds to it, then with
    // the map's and Ultimatum's modifiers, each once. A skill's stored uses read all of these in CooldownPlan instead.
    internal static double TriggerRecoveryRate(Player player,
        IReadOnlyDictionary<uint, int> playerStats, long extraPct = 0) =>
        Math.Max(0.01, (1 + (GolemStat(playerStats, Stat.VirtualCooldownSpeedPlusPct) + extraPct) / 100.0)
            * AreaCooldownRateFactor(player, playerStats));

    // Puts those, and a skill's own final modifier, on a plan of stored uses. It starts from the plan's percent:
    // RecoveryRate already holds the cooldown_recovery_rate override, which would then apply again on the next read.
    static SingleUseCooldown WithAreaCooldown(Player player, SingleUseCooldown plan,
        IReadOnlyDictionary<uint, int> playerStats,
        double more = 1)
    {
        double factor = AreaCooldownRateFactor(player, playerStats) * more;
        if (factor == 1) return plan;
        double rate = Math.Max(0, 1 + plan.RecoveryPercent / 100.0) * factor;
        return plan with { RecoveryPercent = (int)Math.Clamp(Math.Round((rate - 1) * 100), -100, int.MaxValue - 100) };
    }

    static double TriggerCooldownRate(Player player, IReadOnlyDictionary<uint, int> playerStats, SupportedGem gem) =>
        TriggerRecoveryRate(player, playerStats, (long)GolemStat(gem.Stats, Stat.BaseCooldownSpeedPlusPct)
            + GolemStat(gem.Stats, Stat.VirtualCooldownSpeedPlusPct)
            + WardCooldownRecoveryPct(player, playerStats, gem.Stats)
            + SpellslingerCooldownSpeedBonus(gem, playerStats)
            + PactCooldownSpeedPct(player, playerStats, gem)
            + (SkillsFor(player).IsSpell(gem.Effect)
                ? (long)GolemStat(playerStats, Stat.BaseSpellCooldownSpeedPlusPct)
                    + GolemStat(gem.Stats, Stat.BaseSpellCooldownSpeedPlusPct)
                : 0));

    // pact_cooldown_speed_+% recovers a Pact's cooldown however it is cast (Cooldowns.cs for a hand cast).
    static long PactCooldownSpeedPct(Player player, IReadOnlyDictionary<uint, int> playerStats, SupportedGem gem) =>
        IsPactSkill(player, gem.Effect)
            ? (long)playerStats.GetValueOrDefault(Stat.PactCooldownSpeedPlusPct) + gem.Stats.GetValueOrDefault(Stat.PactCooldownSpeedPlusPct)
            : 0;

    public static void TriggerCraftedWeaponSpells(Player player, (int X, int Y) aim, double at)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        // Group crafted-trigger spells by weapon host in native socket order: each weapon triggers up to one spell
        // per skill use, rotating independently and keeping a per-spell cooldown in LinkedTriggersOf(player).
        List<(uint Host, List<(ushort Id, SupportedGem Gem)> Spells)>? byHost = null;
        foreach (var s in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, s.Id);
            if (GolemStat(gem.Stats, Stat.SpellHasTriggerFromCraftedItemMod) == 0
                && !gem.Supports.Any(sup => sup.Effect.Id == "SupportTriggerSpellOnSkillUse")) continue;
            if (!TriggeredSpellExecutable(player, s.Id, gem)) continue;
            byHost ??= [];
            List<(ushort Id, SupportedGem Gem)>? list = null;
            foreach (var entry in byHost)
                if (entry.Host == gem.Host) { list = entry.Spells; break; }
            if (list is null) byHost.Add((gem.Host, list = []));
            list.Add((s.Id, gem));
        }
        if (byHost is null) return;

        var state = LinkedTriggersOf(player);
        double now = Math.Max(at, AreaTime(player));
        var origin = player.Walk.Position(now);
        if (aim == default || aim == (origin.X, origin.Y))
        {
            aim = player.Area.Monsters.Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0 && !e.Value.NonTargetable)
                .OrderBy(e => Dist(origin, e.Value.Walk.Position(now))).ThenBy(e => e.Key)
                .Select(e => e.Value.Walk.Position(now)).FirstOrDefault((origin.X + 20, origin.Y));
        }
        var playerStats = CharacterPlayerStats(player);

        foreach (var (host, candidates) in byHost)
        {
            var key = (host, -1, "CraftedWeapon");
            int next = state.Rotation.TryGetValue(key, out var previous) ? previous.Next : 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                int idx = (next + i) % candidates.Count;
                var (spellId, gem) = candidates[idx];
                if (GemSkillInstanceDisabled(player, gem.Effect, spellId, triggered: true) is not null) continue;
                if (!TriggerCooldownReadyLocked(player, gem.Effect, gem.Level, now)) continue;

                int supportCdMs = GolemStat(gem.Stats, Stat.LocalWeaponTriggerSocketedSpellOnSkillUseDisplayCooldownMs);
                if (supportCdMs <= 0 && gem.Supports.FirstOrDefault(s => s.Effect.Id == "SupportTriggerSpellOnSkillUse") is { } sup)
                    supportCdMs = SkillsFor(player).CooldownMs(sup.Gem.Effect, sup.Gem.Level);
                if (supportCdMs <= 0) supportCdMs = 4000;
                int cdMs = TriggeredSpellCooldownMilliseconds(player, spellId, gem, supportCdMs);

                double rate = TriggerCooldownRate(player, playerStats, gem);
                bool Current() => state.Epoch == player.ProjectileEpoch && CurrentGameRules
                    && ReferenceEquals(state.Rules, CombatLifetime) && session.Active && !player.Paused
                    && player.PlayerLife > 0 && !player.LeavingArea && player.PendingTransfer is null
                    && SameTriggerSource(gem, SupportedSkill(player, spellId));

                var release = PrepareTriggeredPayload(player, session, spellId, aim, Current, options: new()
                {
                    FrostblinkRecovery = bonus =>
                        state.ReadyAt[CanonicalTriggerCooldownKey(player, gem.Effect, gem.Level)] =
                            TriggeredReadyAt(now, cdMs, rate, reset: false, bonus),
                });
                if (release is null) continue;

                if (!PayMana(player, spellId, out uint cost, out uint lifeCost, 100, triggered: true))
                {
                    state.Rotation[key] = (null, (idx + 1) % candidates.Count);
                    break;
                }

                state.ReadyAt[CanonicalTriggerCooldownKey(player, gem.Effect, gem.Level)] =
                    now + SingleUseCooldown.EffectiveSeconds(cdMs, rate, uses: 1);
                state.Rotation[key] = (null, (idx + 1) % candidates.Count);
                release();
                if (cost > 0 || lifeCost > 0)
                    session.Enqueue(() => SendSkillCost(player, lifeCost, "trigger wand cost"));
                break;
            }
        }
    }
}
