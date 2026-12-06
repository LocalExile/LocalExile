using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    // Assassin Toxic Delivery: poisons the player inflicted recently, counted in RecentEvents (pruned to its window and
    // cleared with the player's other recent events).
    const string PoisonsInflictedEvent = "poisons_inflicted";

    static int RecentPoisonDurationPct(Player? player, Func<uint, int> get)
    {
        int perPoison = get(Stat.PoisonDurationPlusPctPerPoisonAppliedRecently);
        if (perPoison == 0 || player is null) return 0;
        long count = player.RecentEvents.Amount(PoisonsInflictedEvent, AreaTime(player));
        if (count <= 0) return 0;
        long pct = count * perPoison;
        // "up to a maximum of 100%" applies to the increase; the reduced form has no cap.
        return ActorScale.Saturate(perPoison > 0 ? Math.Min(100L, pct) : pct);
    }

    static MonsterPoisons.Settings PoisonSettingsFrom(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get,
        IReadOnlyDictionary<uint, int>? local = null, bool projectileAttack = false,
        bool applyTriggeredSpellPoison = false, Player? player = null, string? weaponClass = null)
    {
        var settings = MonsterPoisons.Settings.From(rows, hand, get, local, projectileAttack,
            ActorScale.Saturate((long)UnappliedAilmentDurationPct(player, StatConditions.PoisonedEnemy, get)
                + RecentPoisonDurationPct(player, get)));
        double factor = Math.Max(0, 1 + get(Stat.UniqueVolkuursClutchPoisonDurationPlusPctFinal) / 100d);
        bool alwaysPoisons = applyTriggeredSpellPoison && get(Stat.TriggeredSpellsPoisonOnHit) != 0;
        if (weaponClass is null && player is not null && hand == "off_hand")
            weaponClass = OffhandWeaponFor(player)?.ItemClass;
        bool dagger = hand is "main_hand" or "off_hand" && (WeaponTypeDamage.FamilyOf(weaponClass) == "dagger"
            || WeaponIdentity.AllOneHandMelee(local));
        return settings with
        {
            Seconds = settings.Seconds * factor,
            Chance = alwaysPoisons ? 100 : settings.Chance,
            WeaponCriticalChance = dagger ? ActorScale.Saturate((long)settings.WeaponCriticalChance
                + get(Stat.ChanceToPoisonOnCriticalStrikeWithDaggerPct)) : settings.WeaponCriticalChance,
            TriggeredSpellPoisonsOnHit = alwaysPoisons,
            AllDamageWithTriggeredSpell = applyTriggeredSpellPoison && get(Stat.TriggeredSpellsAllDamageCanPoison) != 0,
        };
    }

    /// <summary>BuffDefinitions row 10 <c>poison</c>.</summary>
    public const ushort PoisonBuffRow = 10;

    /// <summary>A skill's poison damage and duration, as <see cref="SupportedIgnite"/>: its panel poison rows.</summary>
    public static MonsterPoisons.Settings SupportedPoison(Player player, ushort skillId, bool spell,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0,
        SupportedHitInputs? capturedInputs = null, int addedChaos = 0)
    {
        var get = SupportedAilmentStats(player, skillId, playerStats, capturedInputs);
        var inputs = capturedInputs ?? SupportedHitInputsFor(player, skillId, weapon: weapon, addedChaos: addedChaos);
        string hand = inputs?.Secondary == true ? "secondary" : spell ? "spell" : "main_hand";
        var rows = inputs is null ? [] : SupportedAilmentRowsFrom(inputs, hand, additionalIncreased);
        return WithOverheat(player, skillId, PoisonSettingsFrom(rows, hand, get,
            spell ? null : weapon is null ? MainHandLocalSources(player) : weapon.LocalSources,
            applyTriggeredSpellPoison: inputs?.ApplyTriggeredSpellPoison == true, player: player,
            weaponClass: inputs?.WeaponClass));
    }

    /// <summary>The default melee attack's poison, from the rows <see cref="DefaultAttackIgnite"/> reads.</summary>
    public static MonsterPoisons.Settings DefaultAttackPoison(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0, DamageConversion? conversion = null,
        int? accuracy = null, TargetStateEffects targetEffects = default)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        var sourceWeapon = weapon ?? WeaponFor(player);
        var raw = targetEffects.AddBaseTo(
            SupportedAttackDamage.Raw(sourceWeapon, Get, new(accuracy ?? PlayerAccuracy(player, playerStats)), melee: true),
            1.0);
        var damageConversion = targetEffects.ApplyConversionGain(conversion ?? SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(playerStats, Stats, attack: true), sourceWeapon, Get));
        return PoisonSettingsFrom(AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true)
            {
                WeaponStats = sourceWeapon.LocalSources,
                TargetIncreases = targetEffects.AilmentIncreases,
            },
            raw, damageConversion, Get, additionalIncreased),
            "main_hand", Get, sourceWeapon.LocalSources, player: player, weaponClass: sourceWeapon.ItemClass);
    }

    // A landed hit's poison: the chance the panel shows (virtual_total_{hand}_chance_to_poison_on_hit_%: the caster's and
    // the skill's stats, and for an attack its weapon's own, Settings.WeaponChance), then the monster's avoidance. Its damage
    // per second (an independent roll in the non-critical or critical range) and duration come from the hit's panel poison
    // rows (<paramref name="settings"/>, captured with the hit as its ignite's are), so a poison deals what the panel shows:
    // the hit's own increases and the monster's resistance, already in <paramref name="mitigated"/>, must not reach it.
    public static void PoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill = default) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            poisonSkill, out _, out _);
    public static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, out double perSecond, out double seconds) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            default, out perSecond, out seconds, playerOwned: true);

    public static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill, out double perSecond, out double seconds,
        bool playerOwned = true, bool? cursedBeforeHit = null) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            poisonSkill, out perSecond, out seconds, playerOwned, cursedBeforeHit, lightningSkillChance: 0);

    static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill,
        out double perSecond, out double seconds, bool playerOwned, bool? cursedBeforeHit, int lightningSkillChance)
    {
        perSecond = seconds = 0;
        if (target.Dead || target.Life == 0 || settings.Seconds <= 0) return false;
        double phys = mitigated[DamageType.Physical].Min;
        double chaos = mitigated[DamageType.Chaos].Min;

        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint name) => skill is not null && name is var key ? skill.GetValueOrDefault(key) : 0;
        int Get(uint name) => Player(name) + Skill(name);
        bool allDamage = poisonSkill.AllDamage || settings.AllDamageWithTriggeredSpell
            || Get(Stat.AllDamageCanPoison) != 0 || !spell && !settings.Secondary && settings.AllDamageWithWeapon;
        if ((allDamage ? mitigated.MinTotal : phys + chaos) <= 0) return false;

        if (MonsterPoisons.Prohibited(Get)) return false;
        int stackLimit = Get(Stat.CannotPoisonEnemiesWithXPoisons);
        if (Get(Stat.CannotPoisonPoisonedEnemies) != 0 && target.Poisons.Stacks(now) > 0) return false;
        if (stackLimit > 0 && target.Poisons.Stacks(now) >= stackLimit) return false;

        long chance = (long)Get(Stat.BaseChanceToPoisonOnHitPct) + lightningSkillChance + settings.PlacedChance
            + (spell
                ? Get(Stat.SpellsChanceToPoisonOnHitPct)
                : settings.Secondary ? 0
                : Get(Stat.ChanceToPoisonOnHitWithAttacksPct) + settings.WeaponChance + settings.ProjectileChance);
        if (!spell && !settings.Secondary && critical) chance += settings.WeaponCriticalChance;

        if (!spell && !settings.Secondary && settings.MeleeAttack)
            chance += Get(Stat.ChanceToPoisonOnMeleeHitPct);
        if (chaos > 0) chance += Get(Stat.ChaosDamageChanceToPoisonPct);
        bool cursed = cursedBeforeHit ?? (target.HasCurses && target.Curses.HasActive(now));
        if (cursed)
            chance += (long)Get(Stat.ChanceToPoisonPctVsCursedEnemies)
                + Get(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);

        if (!settings.TriggeredSpellPoisonsOnHit
            && (chance <= 0 || !RandomRolls.Chance((int)Math.Clamp(chance, 0, 100), 100, random))) return false;
        if (target.Mods.Effects[Stat.CannotBePoisoned] != 0) return false;
        int avoid = target.Mods.Effects[Stat.AvoidPoisonPct];
        if (avoid > 0 && RandomRolls.Chance(avoid, 100, random)) return false;

        var (min, max) = critical ? (settings.CriticalMin, settings.CriticalMax) : (settings.Min, settings.Max);
        perSecond = min + (Math.Max(min, max) - min) * random.NextDouble();
        seconds = settings.Seconds * MonsterPoisons.SelfDuration(name => target.Mods.Effects[name]);
        // Master Toxicist: "Poisons you inflict during any Flask Effect have N% chance to deal 100% more Damage", rolled for
        // each poison applied.
        int doubleChance = Get(Stat.PathfinderPoisonDamagePlus100PctFinalChanceDuringFlaskEffect) is var finalChance and > 0 && AnyFlaskEffect(player)
            ? Math.Min(finalChance, 100) : 0;
        poisonSkill = poisonSkill with
        {
            AppliedByPlayer = playerOwned,
            QuadrupleChance = !spell && !settings.Secondary ? settings.WeaponQuadrupleDamageChance : 0,
            StackLimit = stackLimit,
        };
        bool additionalAllowed = Get(Stat.CannotInflictAdditionalPoisons) == 0;
        int extraOnFreshTarget = additionalAllowed ? Get(Stat.AdditionalPoisonsPlusToApplyVsNonPoisonedEnemies) : 0;
        int extraWithWeapon = additionalAllowed && !spell && !settings.Secondary ? settings.AdditionalWithWeapon : 0;
        int extraFromChance = additionalAllowed
            && RandomRolls.Chance(Get(Stat.AdditionalPoisonChancePctWhenInflictingPoison), 100, random) ? 1 : 0;
        int applied = ApplyHitPoisonsLocked(target.Poisons, now, perSecond, seconds, extraOnFreshTarget, out double appliedDps,
            doubleChance, random, ActorScale.Saturate((long)extraWithWeapon + extraFromChance), poisonSkill, KillLootSupport.Read(skill),
            owner: player,
            preventsLifeRegeneration: playerOwned && Player(Stat.EnemiesPoisonedByYouCannotRegenLife) != 0);
        if (applied == 0) return false;
        if (playerOwned)
        {
            PlagueBearerOnPoisonInflictedLocked(player, appliedDps * seconds);
            InflictedLocked(player, target, AilmentType.Poison, now + seconds / target.RecipientDebuffRate);
            if (target.Hostile)
            {
                player.RecentEvents.RecordAmount(StatConditions.PoisonedEnemy, now, applied);
                if (Get(Stat.PoisonDurationPlusPctPerPoisonAppliedRecently) != 0)
                    player.RecentEvents.RecordAmount(PoisonsInflictedEvent, now, applied);
            }
            ApplyIcefangChillLocked(player, target, now, Get);
        }
        ReservationPoisonLocked(player, now);
        return true;
    }

    static void ApplyIcefangChillLocked(Player player, SpawnedMonster target, double now, Func<uint, int> get)
    {
        const MonsterElementalAilments.Kind chill = MonsterElementalAilments.Kind.Chill;
        if (get(Stat.NonChilledEnemiesYouPoisonAreChilled) == 0 || !target.Hostile || target.Invulnerable
            || target.Ailments.Magnitude(chill, now) > 0 || MonsterElementalAilments.CannotInflict("chill", get)) return;
        InflictedLocked(player, target, target.Ailments.WithoutDamage(chill, 2, now, get, n => target.Effects[n], stated: 10));
    }

    static int ApplyHitPoisonsLocked(MonsterPoisons target, double now, double perSecond, double seconds, int additional, out double appliedDps,
        int doubleChance = 0, Random? random = null, int additionalAlways = 0, SkillPoisonStats poisonSkill = default,
        KillLootSupport loot = default, Player? owner = null, bool preventsLifeRegeneration = false)
    {
        // Decide whether Lethal Dose applies before inserting any poisons from this hit.
        int extra = additional > 0 && target.Stacks(now) == 0 ? additional : 0;
        extra = ActorScale.Saturate((long)extra + Math.Max(0, additionalAlways));
        if (poisonSkill.StackLimit > 0)
        {
            int remaining = poisonSkill.StackLimit - target.Stacks(now);
            if (remaining <= 0)
            {
                appliedDps = 0;
                return 0;
            }
            extra = Math.Min(extra, remaining - 1);
        }
        int totalDouble = Math.Clamp(doubleChance + poisonSkill.DoubleChance, 0, 100);
        if (poisonSkill.AppliedByPlayer || poisonSkill.QuadrupleChance > 0)
            return ApplyAttributedHitPoisonsLocked(target, now, perSecond, seconds, extra, totalDouble, random,
                poisonSkill, loot, owner, preventsLifeRegeneration, out appliedDps);
        double totalDps = 0;
        int applied = 0;
        void AddPoison()
        {
            double dps = totalDouble > 0 && random is not null && RandomRolls.Chance(totalDouble, 100, random)
                ? perSecond * 2 : perSecond;
            if (!target.Add(now, dps, seconds, loot, owner, preventsLifeRegeneration)) return;
            totalDps += dps;
            applied++;
        }
        AddPoison();
        for (int i = 0; i < extra; i++) AddPoison();
        appliedDps = totalDps;
        return applied;
    }

    static int ApplyAttributedHitPoisonsLocked(MonsterPoisons target, double now, double perSecond, double seconds,
        int extra, int doubleChance, Random? random, SkillPoisonStats stats, KillLootSupport loot, Player? owner,
        bool preventsLifeRegeneration, out double appliedDps)
    {
        appliedDps = 0;
        int applied = 0;
        for (long i = 0; i <= extra; i++)
        {
            double dps = perSecond;
            if (random is not null)
            {
                if (doubleChance > 0 && RandomRolls.Chance(doubleChance, 100, random)) dps *= 2;
                if (stats.QuadrupleChance > 0 && RandomRolls.Chance(stats.QuadrupleChance, 100, random)) dps *= 4;
            }
            if (!target.AddWithSource(now, dps, seconds, loot, owner, stats.AppliedByPlayer, preventsLifeRegeneration)) continue;
            appliedDps += dps;
            applied++;
        }
        return applied;
    }

    static bool PoisonPreventsMonsterCrit(Player player, SpawnedMonster monster, double now,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!monster.Poisons.Poisoned) return false;
        const uint mastery = Stat.EnemiesPoisonedByYouCannotDealCriticalStrikes;
        if (playerStats.GetValueOrDefault(mastery) != 0 && monster.Poisons.HasPoisonFrom(player, now)) return true;
        foreach (var other in AreaPlayers(player))
            if (!ReferenceEquals(other, player) && !other.Closed && !other.LeavingArea
                && monster.Poisons.HasPoisonFrom(other, now) && PlayerStat(other, mastery) != 0)
                return true;
        return false;
    }

    /// <summary>The 0x1c1 for the poison on this monster now, built exactly as the tick builds it: the stacks and
    /// the countdown to the last poison's end, so a hit that shows it and the tick that follows agree on one record.
    /// Only call after a hit applied a poison (the stacks are what the hit added).</summary>
    public static Buff PoisonBuffToShow(Player player, SpawnedMonster m, double now) => new(PoisonBuffRow, player.Id,
        Stacks: (ushort)Math.Clamp(m.Poisons.Stacks(now), 1, ushort.MaxValue),
        U68: Buff.Seconds(m.Poisons.Until - now), Visual: AilmentArtVisual(player, "poison"));

    /// <summary>Stage a hit's poison buff in the area's frame under lock, with the same record the tick shows: the
    /// tick then finds the same buff already shown and sends nothing again. No stat is read here; the stacks and the
    /// countdown are the monster's own counters.</summary>
    public static void ShowPoisonBuff(Player player, uint id, SpawnedMonster m, Buff buff) =>
        ShowDot(player, id, ref m.Poisons.Buff, ref m.Poisons.BuffSource, buff);

    public static async Task TickPoisons(Player player)
    {
        var active = player.Area.ActivePoisonMonsters;
        if (active.Count == 0) return;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, Player? PoisonOwner)>();
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || active.Count == 0) return;
            double now = ProjectileWorldTime(player);
            List<uint>? done = null;
            foreach (uint id in active)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var m)) { (done ??= []).Add(id); continue; }
                if (OwnedGolemActor(player, id, m)) { (done ??= []).Add(id); continue; }
                if (m.Poisons.Idle) { (done ??= []).Add(id); continue; }
                int damage = 0;
                if (m.Dead || m.Life == 0) m.Poisons.ClearAtDeath(now);
                else
                {
                    uint damageToKill = m.Life;
                    if (m.Effects[Stat.ChaosDamageDoesNotBypassEnergyShield] != 0
                        || m.Effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] != 0)
                        damageToKill = (uint)Math.Min(uint.MaxValue, (long)m.Life + MonsterEnergyShieldOf(m).Current);
                    if (MaimDotTaken.TryGetValue(m, out var maim) && maim.Overlaps(m.Poisons.AccruedThrough, now))
                        damage = m.Poisons.Advance(now, maim.Boundaries(m.Poisons.AccruedThrough, now),
                            at => MonsterDotTaken(m, DamageType.Chaos, at), damageToKill);
                    else damage = m.Poisons.Advance(now, MonsterDotTaken(m, DamageType.Chaos, now, maimTaken: 0), damageToKill);
                }
                if (damage > 0)
                {
                    int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, chaos: true, AreaTime(player));
                    bool stageStarts = false;
                    var source = m.Poisons.LethalPoisonOwner;
                    var credited = source is null ? player : DotOwner(player, source);
                    if (lifeDamage > 0)
                        (m.Life, stageStarts) = credited is null ? TakeAreaDamageLocked(player.Area, m, lifeDamage, now)
                            : TakeOwnerDamageLocked(credited, m, lifeDamage, poisonDeath: true);
                    m.Aggro = m.Life > 0;
                    if (m.Life == 0)
                    {
                        if (credited is null) CaptureLootAilmentsAtDeath(m, now);
                        m.Dead = true;
                        CleanupDeadMonsterLocked(player.Area, id, m);
                        if (source is not null) m.LastHitBy = credited;
                        if (credited is not null) CollectVaalSoulAtDeathLocked(credited, m);
                        m.Poisons.ClearAtDeath(now, poisonDeath: true);
                        RecordDegenLoot(player.Area, m, m.Poisons.DeathLootAt ?? now, m.Poisons.DeathLoot);
                    }
                    hits.Add((id, m, m.Life, source));
                    if (stageStarts) CommitBossStage(player, id, m, now);
                }
                if (m.Dead || m.Life == 0 || !m.Poisons.Poisoned)
                {
                    EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
                    if (m.Poisons.Idle) (done ??= []).Add(id);
                }
                else
                {
                    // The stacks and the countdown to the last poison's end; a new poison moves both.
                    ShowDot(player, id, ref m.Poisons.Buff, ref m.Poisons.BuffSource, PoisonBuffToShow(player, m, now));
                }
            }
            if (done is not null) foreach (uint id in done) active.Remove(id);
        }
        foreach (var (id, m, life, source) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            if (life == 0 && DotDeathKind(m, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                        orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u),
                    $"0x01b1 monster 0x{id:x} ({m.Label}) died of poison");
            else
                Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) died of poison" : null);
            if (life == 0)
            {
                if (source is not null && DotOwner(player, source) is null)
                    await MonsterKilled(player, id, m, byMinion: true, byHit: false);
                else await DotKilled(player, id, m);
            }
        }
    }
}
