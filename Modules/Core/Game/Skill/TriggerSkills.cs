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
            _ => s.Effect.Id == "SupportCastWhenDamageTaken",
        });

    public static string? TriggerOnlyReason(SupportedGem gem) => TriggerOnlyReason(gem, null);

    static string? TriggerOnlyReason(SupportedGem gem, Player? player)
    {
        if (gem.WornGrant is { EffectId: JunBloodRageEffect })
            return "the granting item triggers Blood Rage when you kill an enemy";
        if (gem.WornGrant is { EffectId: JorrhastAnimateWeaponEffect })
            return "the granting item triggers Animate Weapon when you kill an enemy";
        if (gem.WornGrant is { } judgement && IsJudgementPayload(judgement.EffectId))
            return "this spell is triggered by Queen's Demand";
        if ((gem.Granted && gem.Stats.GetValueOrDefault(Stat.TriggerOnWardBreakPctChance) > 0)
            || gem.Supports.Any(s => SupportHas(s, Stat.TriggerOnWardBreakPctChance)))
            return "this spell can only trigger when Ward breaks";
        if (gem.Granted && gem.Stats.GetValueOrDefault(Stat.CastOnElementalSpellUsePct) > 0)
            return "this spell can only trigger when you cast an elemental spell";
        if (gem.Stats.GetValueOrDefault(Stat.SpellslingerTriggerOnWandAttackPct) > 0)
            return "this spell can only trigger when Spellslinger fires it";
        if (CooldownTriggerSupport(gem) is { } timed)
            return timed.Effect.Id == AutoexertionSupport
                ? "this warcry can only be triggered by Autoexertion" : "this spell can only be triggered by Automation";
        if (gem.WornGrant is { } grant && EffectRules.MarkFamily(grant.EffectId) is not null)
            return "this mark is triggered by the granting item";
        if (gem.WornGrant is { EffectId: GuardianWeaponEffect })
            return "Animate Guardian's Weapon triggers from a qualifying minion kill";
        if (GolemStat(gem.Stats, Stat.CastOnLoseCatsStealth) != 0)
            return "this skill can only trigger when Cat's Stealth is lost";
        // A granted skill an effect rule triggers (a row keyed by one of its own stats) is never used by hand.
        if (gem.WornGrant is { } worn && EffectRules.CarrierRuleFor(player, SkillCarrier, key => GolemStat(gem.Stats, key), worn.EffectId))
            return "this skill is triggered by the item that grants it";
        if (gem.Supports.Any(s => s.Effect.Id == "SupportCastWhenDamageTaken"))
            return "this skill can only trigger when damage is taken";
        if (gem.Supports.Any(s => SupportHas(s, Stat.CastOnStunnedPct)))
            return "this skill can only trigger when stunned";
        if (gem.Supports.Any(s => SupportHas(s, Stat.CastOnDeathPct)))
            return "this skill can only trigger when you die";
        if (gem.Stats.GetValueOrDefault(Stat.SupportManaforgedArrowsManaCostPctThreshold) > 0)
            return "this skill can only trigger after spending Mana on another bow attack";
        if (GolemStat(gem.Stats, Stat.CastSpellOnLinkedAttackCrit) != 0)
            return "this skill can only trigger on a linked attack critical strike";
        if (GolemStat(gem.Stats, Stat.CastSpellOnLinkedMeleeKill) != 0)
            return "this skill can only trigger on a linked melee attack's kill";
        if (GolemStat(gem.Stats, Stat.TriggerOnTriggerLinkTargetHit) != 0)
            return "this skill can only trigger on an Intuitive Link target's hit";
        if (GolemStat(gem.Stats, Stat.CastSpellWhileLinkedSkillChannelling) != 0)
            return "this skill can only trigger while a linked skill is channelled";
        if (gem.Stats.GetValueOrDefault(CrucibleChannelSpell) != 0)
            return "this spell triggers when you channel Blade Flurry or Charged Dash";
        if (GolemStat(gem.Stats, Stat.UniqueCosprisMaliceColdSpellsTriggered) != 0)
            return "this skill can only trigger on a melee critical strike with the item it is socketed in";
        if (GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) != 0)
            return "this warcry can only trigger when you lose an Endurance Charge";
        if (FocusTriggerSupport(gem) is not null)
            return "this spell can only trigger when you Focus";
        if (IsSocketedFlameDashPayload(gem))
            return "this Flame Dash triggers on use of a skill socketed in its weapon";
        if (gem.WornGrant is { } weaponGrant && IsMoonbenderWarp(weaponGrant))
            return "Lightning Warp can only trigger on a hit with the granting weapon";
        if (BowKillSupport(gem) is not null)
            return "this skill can only trigger on a kill with the bow it is socketed in";
        if (IsKitavaSpell(gem))
            return "this skill can only trigger when an upfront skill cost meets the helmet's threshold";
        if (SocketedKillSupport(gem) is not null)
            return "this skill can only trigger on a kill";
        if (PoetsPenSupport(gem) is not null)
            return "this spell can only trigger on an attack with its weapon";
        if (AsenathSupport(gem) is not null)
            return "this spell can only trigger on a bow attack";
        if (MaloneySupport(gem) is not null)
            return "this bow skill can only be triggered by the quiver";
        if (GolemStat(gem.Stats, Stat.UniqueMjolnerLightningSpellsTriggered) != 0)
            return "this skill can only trigger on a hit with the item it is socketed in";
        if (gem.Stats.GetValueOrDefault(Stat.SpellIsTriggeredOnHit) != 0)
        {
            if (gem.Supports.Any(s => s.Effect.Id == SocketedFireOnHitSupport))
                return "this spell can only trigger on a hit with the weapon it is socketed in";
            if (gem.Supports.Any(s => s.Effect.Id == UnarmedMeleeCriticalSupport))
                return "this spell can only trigger on an unarmed melee critical strike";
        }
        if (GolemStat(gem.Stats, Stat.SkillTriggeredBySnipe) != 0)
            return "this skill can only be triggered by Snipe";
        if (GolemStat(gem.Stats, Stat.TriggeredByFissureSupport) != 0)
            return "Fissure triggers on a supported slam's ground impact";
        if (GolemStat(gem.Stats, Stat.TriggeredByCrystalfallSupport) != 0)
            return "Falling Crystal triggers on a supported slam hit";
        if (GolemStat(gem.Stats, Stat.TriggeredByFoulgraspSupport) != 0)
            return "Foulgrasp triggers when a supported Brand is recalled";
        if (GolemStat(gem.Stats, Stat.TriggeredPrismaticBurst) != 0)
            return "Prismatic Burst triggers on a supported attack hit";
        if (GolemStat(gem.Stats, Stat.TriggeredHextoad) != 0)
            return "Bursting Toad triggers from a supported cursed ground";
        if (GolemStat(gem.Stats, Stat.TriggeredByInfernalCry) != 0)
            return "Combust triggers on an attack exerted by Infernal Cry";
        if (GolemStat(gem.Stats, Stat.TriggeredByShockwaveSupport) != 0)
            return "this Shockwave triggers on supported melee hits";
        if (GolemStat(gem.Stats, Stat.TriggeredByPyreSupport) != 0)
            return "Call the Pyre triggers on supported melee hits against ignited enemies";
        if (GolemStat(gem.Stats, Stat.TriggeredByBonespireSupport) != 0)
            return "Seize the Flesh triggers on use of a supported warcry";
        if (GolemStat(gem.Stats, Stat.TriggeredByKineticInstabilitySupport) != 0)
            return "Kinetic Flux triggers from attacks supported by Kinetic Instability";
        if (GolemStat(gem.Stats, Stat.TriggeredByVoidstormSupport) != 0)
            return "Voidstorm triggers when a supported ranged attack lands";
        if (GolemStat(gem.Stats, Stat.TriggeredBySupportMovement) != 0)
            return "Windburst triggers on a supported attack hit after moving";
        if (GolemStat(gem.Stats, Stat.TriggeredByHivebornSupport) != 0)
            return "Summon Hiveborn triggers when you use a supported offering";
        if (gem.WornGrant is { } cascade && IsStormCascadeGrant(cascade))
            return "Storm Cascade triggers when you attack";
        if (gem.WornGrant is { } consecrate && IsConsecrateGrant(consecrate))
            return "Consecrate triggers on a critical hit against an enemy";
        if (gem.WornGrant is { } offering && IsQueensHungerOffering(offering))
            return "this offering is triggered by The Queen's Hunger";
        if (gem.WornGrant is { EffectId: GoreShockwaveEffect })
            return "Gore Shockwave triggers on melee hits with at least 150 Strength";
        if (GolemStat(gem.Stats, Stat.TriggeredByDivineCry) != 0)
            return "this spell triggers on an attack exerted by Battlemage's Cry";
        if (GolemStat(gem.Stats, Stat.InfernalBoltTriggeredWhenTotemWithThisSkillHitByEnemy) != 0)
            return "Avenging Flame triggers when its totem is hit by an enemy";
        if (GolemStat(gem.Stats, Stat.TriggerOnSkillUsePctIfYouHaveASpiritCharge) > 0)
            return "Spirit Burst triggers on skill use while a Spirit Charge is held";
        if (gem.Effect >= 0)
        {
            string effect = Skills.EffectId(gem.Effect) ?? "";
            if (IsDoomBlastEffect(effect)) return "Doom Blast triggers when a supported hex ends";
            if (effect == SummonSacredWispEffect) return "Sacred Wisps are summoned by a supported wand hit";
            if (IsRelicSkill(effect)) return "Summon Elemental Relic triggers automatically; manual use is unavailable";
        }
        if (gem.Supports.Any(s => s.Effect.Added.Contains(36)
            && EffectRules.FastFor(player).TriggersOnBlock(s.Stats)))
            return "this socketed spell triggers when you block";
        if (GolemStat(gem.Stats, Stat.SpellUncastableIfTriggerable) != 0
            || gem.Supports.Any(s => s.Effect.Added.Contains(36)))
            return "this trigger has no server executor; manual use is unavailable";
        return null;
    }
    static bool SameTriggerSource(SupportedGem a, SupportedGem b) => a.Effect == b.Effect && a.Level == b.Level
        && a.WornGrant == b.WornGrant && a.Quality == b.Quality && a.Host == b.Host && a.Group == b.Group && (a.SourceGem is null ? b.SourceGem is null
            : b.SourceGem is not null && ReferenceEquals(PlayerInventories.GemIdentity(a.SourceGem), PlayerInventories.GemIdentity(b.SourceGem)))
        && a.Supports.Select(s => s.Gem).SequenceEqual(b.Supports.Select(s => s.Gem));

    // Every payload needs an independent executor; unsupported mechanics stay unavailable.
    static bool TriggeredSpellExecutable(Player player, ushort id, SupportedGem gem) => SkillsFor(player).IsSpell(gem.Effect)
        && !SkillsFor(player).IsAttack(gem.Effect) && (!SkillsFor(player).IsTravel(gem.Effect)
            || IsRegularLightningWarp(SkillsFor(player).EffectId(gem.Effect))
            || SkillsFor(player).EffectId(gem.Effect) is CorpseBodyswapEffect or BodyswapSacrificeEffect
            || IsSocketedFlameDashPayload(gem)
            || FocusTriggerSupport(gem) is not null && CooldownTriggerSelfBuff(SkillsFor(player).EffectId(gem.Effect)))
        && !SkillsFor(player).IsRetaliation(gem.Effect)
        && Supports.Of(gem.Effect)?.Types.Contains(47) != true && PlacedKind(gem) is (false, false)
        && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1
        && SupportedReservation(player, id) is null && SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null
        && (IsSocketedFlameDashPayload(gem) || TriggerPayloadAvailable(player, gem));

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
        if (kind == IncomingTriggerKind.DamageTaken) TriggerGlimpseOfEternityWhenHitLocked(player, at, attacker);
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
            if (counter.Pending || at < counter.ReadyAt || at < LinkedTriggersOf(player).ReadyAt.GetValueOrDefault(gem.Effect)) continue;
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
                int threshold = gem.Stats.GetValueOrDefault(Stat.CastOnDamageTakenThreshold);
                if (threshold <= 0) continue;
                threshold = (int)Math.Clamp((long)threshold * Math.Max(0L, 100L
                    + gem.Stats.GetValueOrDefault(Stat.CastWhenDamageTakenTriggerThresholdPlusPct)) / 100, 1, int.MaxValue);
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
                    var aim = player.Area.Monsters.Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0)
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
                if (now < LinkedTriggersOf(player).ReadyAt.GetValueOrDefault(gem.Effect)) continue;
                if (!state.Counters.TryGetValue(request.Skill, out var current) || !ReferenceEquals(current, counter)
                    || !SameTriggerSource(counter.Gem, gem)
                    || GemSkillInstanceDisabled(player, gem.Effect, request.Skill, triggered: true) is not null
                    || !TriggerPayloadAvailable(player, gem)) continue;
                var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == request.Skill);
                if (skill.Name is null) continue;
                var support = IncomingTriggerSupport(gem, kind);
                if (support is null) continue;
                bool Current() => state.Epoch == player.ProjectileEpoch && CurrentGameRules
                    && ReferenceEquals(state.Rules, CombatLifetime) && session.Active && !player.Paused
                    && player.PlayerLife > 0 && !player.LeavingArea && player.PendingTransfer is null
                    && SameTriggerSource(gem, SupportedSkill(player, skillId));
                if (TryReleaseAutomaticPayload(player, session, skillId, gem, support, request.Aim, Current, now,
                    label, out double readyAt, request.Target))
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
                        if (!monster.Hostile || monster.Dead || monster.Life == 0) continue;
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

    static bool TryReleaseAutomaticPayload(Player player, ProjectileSession session, ushort skillId, SupportedGem gem,
        GemSupports.Applied? support, (int X, int Y) aim, Func<bool> current, double now, string label, out double readyAt,
        uint triggerTarget = 0, bool allowDead = false)
    {
        readyAt = 0;
        if (!current()) return false;
        var release = PrepareTriggeredPayload(player, session, skillId, aim, current, triggerTarget: triggerTarget, allowDead: allowDead);
        if (release is null || !PayMana(player, skillId, out uint mana, out uint life, 100, triggered: true, allowDead: allowDead)) return false;
        var playerStats = CharacterPlayerStats(player);
        int milliseconds = TriggeredSpellCooldownMilliseconds(player, skillId, gem,
            support is { } trigger ? SkillsFor(player).CooldownMs(trigger.Gem.Effect, trigger.Gem.Level) : 0);
        long speedPct = (long)playerStats.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct)
            + gem.Stats.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct)
            + gem.Stats.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct)
            + WardCooldownRecoveryPct(player, playerStats, gem.Stats)
            + SpellslingerCooldownSpeedBonus(gem, playerStats);
        if (SkillsFor(player).IsSpell(gem.Effect))
            speedPct += (long)playerStats.GetValueOrDefault(Stat.BaseSpellCooldownSpeedPlusPct)
                + gem.Stats.GetValueOrDefault(Stat.BaseSpellCooldownSpeedPlusPct);
        double rate = Math.Max(0, 1 + speedPct / 100d);
        readyAt = milliseconds == 0 ? now : rate > 0 ? now + milliseconds / 1000d / rate : double.PositiveInfinity;
        LinkedTriggersOf(player).ReadyAt[gem.Effect] = readyAt;
        release();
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

    static double TriggerCooldownRate(Player player, IReadOnlyDictionary<uint, int> playerStats, SupportedGem gem) => Math.Max(0.01,
        1 + (GolemStat(playerStats, Stat.VirtualCooldownSpeedPlusPct)
            + GolemStat(playerStats, Stat.BaseSpellCooldownSpeedPlusPct)
            + GolemStat(gem.Stats, Stat.BaseSpellCooldownSpeedPlusPct)
            + GolemStat(gem.Stats, Stat.BaseCooldownSpeedPlusPct)
            + GolemStat(gem.Stats, Stat.VirtualCooldownSpeedPlusPct)
            + WardCooldownRecoveryPct(player, playerStats, gem.Stats)
            + SpellslingerCooldownSpeedBonus(gem, playerStats)) / 100.0);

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
            aim = player.Area.Monsters.Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0)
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
                if (now < state.ReadyAt.GetValueOrDefault(gem.Effect)) continue;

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

                var release = PrepareTriggeredPayload(player, session, spellId, aim, Current);
                if (release is null) continue;

                if (!PayMana(player, spellId, out uint cost, out uint lifeCost, 100, triggered: true))
                {
                    state.Rotation[key] = (null, (idx + 1) % candidates.Count);
                    break;
                }

                state.ReadyAt[gem.Effect] = now + (cdMs / 1000.0) / rate;
                state.Rotation[key] = (null, (idx + 1) % candidates.Count);
                release();
                if (cost > 0 || lifeCost > 0)
                    session.Enqueue(() => SendSkillCost(player, lifeCost, "trigger wand cost"));
                break;
            }
        }
    }
}
