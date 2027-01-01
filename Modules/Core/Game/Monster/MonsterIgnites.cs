using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static MonsterIgnites.Settings IgniteSettingsFrom(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get,
        Player? player = null)
    {
        var settings = MonsterIgnites.Settings.From(rows, hand, get,
            get(Stat.BaseElementalStatusAilmentDurationPlusPct)
            + UnappliedAilmentDurationPct(player, StatConditions.IgnitedEnemy, get));
        double factor = Math.Max(0, 1 + get(Stat.EmberglowIgniteDurationPlusPctFinal) / 100d)
            * Math.Max(0, 1 + get(Stat.UniqueReplicaVolkuursGuidanceIgniteDurationPlusPctFinal) / 100d);
        return settings with
        {
            Seconds = get(Stat.ApplyScorchInsteadOfIgnite) == 0 ? settings.Seconds * factor : 0,
            Loot = KillLootSupport.Read(get),
            PreventsWitherExpiry = get(Stat.EnemiesYouIgniteWitherDoesNotExpire) != 0,
            TakenAsChaos = get(Stat.EnemiesYouIgniteTakeChaosDamageFromIgniteInstead) != 0,
        };
    }

    /// <summary>BuffDefinitions row 0 <c>ignited</c> ("You're on fire", BuffVisuals 2: the burning flames).</summary>
    public const ushort IgnitedBuffRow = 0;

    // The increases the wiki's Ignite lists (Damage, Damage over Time, Elemental, Fire, Burning, Ignite Damage) and
    // ailment damage; hit-only ones (spell, area, attack, melee damage) never reach an ailment.
    static readonly uint[] IgniteIncreases = [Stat.DamagePlusPct, Stat.OnWeaponGlobalDamagePlusPct, Stat.DamageOverTimePlusPct, Stat.ElementalDamagePlusPct, Stat.FireDamagePlusPct,
        Stat.FireDamageOverTimePlusPct, Stat.BurnDamagePlusPct, Stat.IgniteDamagePlusPct, Stat.BaseAilmentDamagePlusPct];

    /// <summary>
    /// The ignite a granted skill's hit inflicts on <paramref name="m"/>, or null (wiki Ignite), for a hit without the
    /// panel's ignite rows (Abberath's Fury: <see cref="TriggerFootstepSkill"/>). The hit needs fire damage
    /// (<paramref name="baseFire"/>: its base and added fire damage after conversion, before any increase) and a critical
    /// strike (always ignites) or the chance (base_chance_to_ignite_%, chance_to_ignite_%, chance_to_freeze_shock_ignite_%);
    /// the ignite prohibitions (MonsterElementalAilments.CannotInflict) stop it. It burns 90% of that fire per second (Ailments.Ignite) × the ignite increases ×
    /// <paramref name="more"/> × the damage over time multipliers (critical_ailment_dot_multiplier_+ on a critical strike:
    /// Character.ot's 50, PanelStatDefaults), for 4 s × increased
    /// ignite duration × the monster's base_self_ignite_duration_-%; the "faster" stats as in
    /// <see cref="MonsterIgnites.Settings.From"/>. <paramref name="attacker"/> gives the player's and the skill's stats.
    /// </summary>
    public static DamageOverTime? IgniteFromHit(double baseFire, bool critical, Func<uint, int> attacker, double more,
        SpawnedMonster m, Random random, Player? player = null)
    {
        if (baseFire <= 0 || attacker(Stat.ApplyScorchInsteadOfIgnite) != 0
            || MonsterElementalAilments.CannotInflict("ignite", attacker)
            || attacker(Stat.NeverAnyAilment) != 0 || attacker(Stat.NeverDamagingAilments) != 0
            || attacker(Stat.DealNoIgniteDamageOverTime) != 0
            || DamageStats.ProhibitedOverTime(DamageType.Fire, attacker)) return null;
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && attacker(Stat.KeystoneAilmentCrit) != 0) return null;
        int chance = ActorScale.Saturate((long)attacker(Stat.BaseChanceToIgnitePct) + attacker(Stat.ChanceToIgnitePct)
            + attacker(Stat.ChanceToFreezeShockIgnitePct) + m.Effects[Stat.ChanceToBeIgnitedPct]
            + (attacker(Stat.AlwaysIgnite) != 0 ? 100 : 0));
        if ((!critical || attacker(Stat.CriticalStrikesDoNotAlwaysIgnite) != 0
                || m.Effects[Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments] != 0)
            && !RandomRolls.Chance(chance, 100, random)) return null;
        double multiplier = 1 + (attacker(Stat.DotMultiplierPlus) + attacker(Stat.FireDotMultiplierPlus) + attacker(Stat.IgniteDotMultiplierPlus)
            + (critical ? attacker(Stat.CriticalAilmentDotMultiplierPlus) + attacker(Stat.CriticalIgniteDotMultiplierPlus) : 0)) / 100.0;
        var ignite = GameServer.Core.World.Ailments.Ignite(DamagePacket.Of(DamageType.Fire, baseFire, baseFire),
            IgniteIncreases.Sum(attacker), more * multiplier);
        double faster = MonsterIgnites.Faster(attacker);
        double seconds = faster > 0 ? ignite.RemainingSeconds * Math.Max(0, 1 + (attacker(Stat.IgniteDurationPlusPct)
            + UnappliedAilmentDurationPct(player ?? Program.ActingPlayer.Value, StatConditions.IgnitedEnemy, attacker)) / 100.0)
            * MonsterIgnites.SelfDuration(name => m.Effects[name]) / faster : 0;
        return ignite.DamagePerSecond > 0 && seconds > 0
            ? ignite with { DamagePerSecond = ignite.DamagePerSecond * faster, RemainingSeconds = seconds } : null;
    }

    /// <summary>Puts a worked-out ignite on a living monster (in the area's frame): the packets that show it
    /// (<see cref="ShowIgnitedLocked"/>), or null when nothing was added.</summary>
    public static List<byte[]>? IgniteLocked(Player player, uint id, SpawnedMonster m, DamageOverTime ignite, double now)
    {
        if (m.Dead || m.Life == 0) return null;
        double freshRecovery = LifeOnFreshIgnite(player, m, now);
        if (!m.Ignites.Add(now, ignite.DamagePerSecond, ignite.RemainingSeconds,
                aggravated: false, spread: 0, damageTakenPct: UtilityFlaskStat(player, UtilityFlasks.IgnitedDuringEffectTakenStat),
                malediction: UtilityFlaskStat(player, UtilityFlasks.IgnitedDuringEffectMaledictionStat) != 0
                    || PlayerStat(player, Stat.IgnitedEnemiesHaveMalediction) != 0,
                spreadOwner: player)) return null;
        player.Area.ActiveIgniteMonsters.Add(id);
        player.Area.RecentlyIgnitedMonsters.Add(id);
        if (PlayerStat(player, Stat.EnemiesYouIgniteTakeChaosDamageFromIgniteInstead) != 0) m.Ignites.SetLastTakenAsChaos();
        RecoverLifeOnIgniteLocked(player, freshRecovery, includeExisting: false);
        m.Ignites.SetLastPhysicalConversion(PlayerStat(player, Stat.EnemiesIgnitedByYouHavePhysicalDamagePctConvertedToFire));
        if (m.Hostile && PlayerStat(player, Stat.EnemiesYouIgniteWitherDoesNotExpire) != 0)
        {
            m.Ignites.SetLastPreventsWitherExpiry();
            ExtendWitherThroughIgniteLocked(m, now, now + ignite.RemainingSeconds / m.Ignites.ExpiryRate);
        }
        m.Ignites.SetLastOwnAilment(true);
        double igniteUntil = now + ignite.RemainingSeconds / m.Ignites.ExpiryRate;
        InflictedLocked(player, m, AilmentType.Ignite, igniteUntil);
        if (m.Hostile)
        {
            player.RecentEvents.Record(StatConditions.IgnitedEnemy, now);
            ApplyPolaricAshOnIgniteLocked(player, m, now);
            DraugurflameOnIgniteLocked(player, now, ignite.DamagePerSecond);
        }
        ShowDotBuffLocked(player, id, m.Ignites, IgnitedBuffRow, now);
        return [];
    }

    // SkillArtVariations / BuffVisualsArtVariations ("ignite", 14 -> BuffVisuals 1490 ignite_unique_blackflame).
    const int BlackflameIgniteArtVariation = 14;

    // The ignited (or bleeding) buff's timer runs to the monster's last ignite's (bleed's) end: every new one sends it
    // again (the old instance off first). In the area's frame.
    // A proliferating ignite's buff goes as an aura source with its radius (AddBuff flags bit0): the client then draws
    // the row's BuffVisuals EPKFiles2, the Elemental Proliferation flames (supports/aurafy/fire, large_fire), in place of
    // EPKFiles1. The aura and the plain buff are two keys, so the other one is taken off.
    static void ShowDotBuffLocked(Player player, uint id, MonsterIgnites set, ushort row, double now) =>
        ShowDotBuffLocked(player, id, set, row, now, by: player);

    // by: whose damage over time it is, their id and art, when not of the player whose tick shows it.
    static void ShowDotBuffLocked(Player player, uint id, MonsterIgnites set, ushort row, double now, Player by) =>
        SendDotBuffLocked(player, id, set, row, by.Id, row == IgnitedBuffRow
                ? AilmentArtVisual(by, "ignite") ?? (set.TakenAsChaosAt(now) ? Art?.BuffVisual("ignite", BlackflameIgniteArtVariation) : null)
                : row == LabyrinthTrials.BleedingBuffRow ? AilmentArtVisual(by, "bleed") : null, now);

    /// <summary>The visual a spreading ailment's buff goes with: a variation without aura art would draw nothing, so the
    /// row's own (the Elemental Proliferation art) stands in for it.</summary>
    static ushort? AuraVisual(ushort? visual) => visual is ushort row && Art?.HasAuraArt(row) == false ? null : visual;

    static void SendDotBuffLocked(Player player, uint id, MonsterIgnites set, ushort row, uint source, ushort? visual, double now)
    {
        int aura = row == IgnitedBuffRow ? set.AuraRadius(now) : 0;
        bool wasAura = set.BuffAura > 0;
        if (set.Buff is ushort shown && (wasAura != aura > 0 || wasAura && (shown != row || set.BuffSource != source)))
            player.Area.Buffs.Clear(id, shown, set.BuffSource, auraSource: wasAura);
        ShowDot(player, id, ref set.Buff, ref set.BuffSource, new Buff(row, source, U68: Buff.Seconds(set.RemainingBase(now)),
            Visual: aura > 0 ? AuraVisual(visual) : visual, AuraSource: aura > 0) { AuraRadius = AuraRadiusByte(aura),
                // Only an ignite's timer is corrected when the rate changes (RefreshIgniteAuraLocked).
                ExpiryRate = row == IgnitedBuffRow ? set.ExpiryRate : 1 });
        set.BuffAura = aura;
        (set.BuffUntil, set.BuffRate) = (set.Until, set.ExpiryRate);
        set.BuffVisual = visual;
    }

    /// <summary>Sends a burning monster's ignited buff again when its proliferation radius changed (a spreading ignite
    /// started or ran out under a longer one), so the aura art follows it, and when its timer is off (a copy that burns
    /// longer came or went while it was showing, or the monster's debuff expiry rate changed). The buff keeps the
    /// source and art it was shown with, whoever drives the area's tick. Once per AI tick, after the copies are applied:
    /// their ends count.</summary>
    static void RefreshIgniteAuraLocked(Player player, uint id, SpawnedMonster m, double now)
    {
        var set = m.Ignites;
        if (set.Buff != IgnitedBuffRow || m.Dead || m.NonTargetable || !set.BurningAt(now)) return;
        if (set.BuffRate == set.ExpiryRate && !MonsterElementalAilments.TimerOff(set.BuffUntil, set.Until, now)
            && set.AuraRadius(now) == set.BuffAura) return;
        SendDotBuffLocked(player, id, set, IgnitedBuffRow, set.BuffSource, set.BuffVisual, now);
    }

    /// <summary>Takes a damage-over-time set's buff off, the aura key included when it went as a proliferation aura.</summary>
    internal static void EndDotBuffLocked(Player player, uint id, MonsterIgnites set)
    {
        if (set.Buff is ushort shown) player.Area.Buffs.Clear(id, shown, set.BuffSource, auraSource: set.BuffAura > 0);
        set.Buff = null;
        set.BuffAura = 0;
        set.BuffUntil = 0;
        set.BuffVisual = null;
    }

    // A damage-over-time set's buff on an entity: one row from one source (the set keeps its key), set when it starts or
    // its end moves; another source's or row's goes first.
    internal static void ShowDot(Player player, uint id, ref ushort? row, ref uint source, Buff buff)
    {
        if (row is ushort shown && (shown != buff.Row || source != buff.Source)) player.Area.Buffs.Clear(id, shown, source);
        player.Area.Buffs.Set(id, buff);
        (row, source) = (buff.Row, buff.Source);
    }

    internal static void EndDot(Player player, uint id, ref ushort? row, uint source)
    {
        if (row is ushort shown) player.Area.Buffs.Clear(id, shown, source);
        row = null;
    }

    // The art of the ailments the player causes: BuffVisualsArtVariations' Id and the derived stat SkillArtVariations
    // names for it. The value is that of the skill that last worked out its ailments (a worn Skill Gem Effect's
    // ignite_art_variation …, or gloves that restyle ailments), kept per connection. The buff names its BuffVisuals row,
    // as every buff whose art follows a variation does (11-skills.md §12); 0 keeps the buff's own art.
    static readonly (string Buff, uint Stat)[] AilmentArtStats =
    [
        ("ignite", Stat.VirtualIgniteVisualOverride),
        ("poison", Stat.VirtualPoisonArtVariation),
        ("bleed", Stat.VirtualBleedArtVariation),
        ("shock", Stat.VirtualShockArtVariation),
        ("chill", Stat.VirtualChillArtVariation),
        ("freeze", Stat.VirtualFreezeArtVariation),
    ];

    static readonly Store<Player, System.Collections.Concurrent.ConcurrentDictionary<string, int>> AilmentArt = new();

    /// <summary>Notes the art of the ailments this skill's use can cause (AilmentArt), where its ignite is worked out:
    /// its gem's worn Skill Gem Effect's stats and the character's cosmetics, by the client's rules (DerivedArt).</summary>
    public static void NoteIgniteArt(Player player, ushort skillId)
    {
        var worn = new Dictionary<uint, int>();
        uint gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId).Gem;
        if (gem != 0)
            foreach (var (key, cosmetic) in CharacterSaves.SkillCosmetics(CharacterName(player)))
                if (CharacterSaves.SkillCosmeticGem(key) == gem && Mtx.Resolve(cosmetic) is { } record && SavedSkillEffect(player, gem, key, record.MtxTypeHash) is { } fx)
                    foreach (var (k, v) in fx.Stats) worn[k] = v;
        var derived = SkillCosmeticDerivedStats(player, worn).ToDictionary(s => s.Stat, s => s.Value);
        var noted = AilmentArt.GetOrCreateValue(player);
        foreach (var (buff, stat) in AilmentArtStats)
            noted[buff] = stat is var key ? derived.GetValueOrDefault(key) : 0;
    }

    /// <summary>The settings as given, with the skill's ignite art noted (for an object initializer).</summary>
    public static MonsterIgnites.Settings NotedIgnite(Player player, ushort skillId, MonsterIgnites.Settings settings)
    {
        NoteIgniteArt(player, skillId);
        return settings;
    }

    /// <summary>The BuffVisuals row an ailment's buff shows ("ignite", "poison", "bleed"), null for the buff's own.</summary>
    public static ushort? AilmentArtVisual(Player player, string buff) =>
        AilmentArt.TryGetValue(player, out var art) && art.GetValueOrDefault(buff) is int variation and not 0
            ? Art.BuffVisual(buff, variation) : null;

    /// <summary>What a skill's hit can ignite with, as a projectile captures it at release: the skill's ignite rows in the
    /// main hand for an attack (the spell's for a spell; <paramref name="weapon"/>: a shield skill's shield) and the
    /// chance from <paramref name="player"/> and the skill's stats.</summary>
    public static MonsterIgnites.Settings SupportedIgnite(Player player, ushort skillId, bool spell,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0,
        SupportedHitInputs? capturedInputs = null)
    {
        var get = SupportedAilmentStats(player, skillId, playerStats, capturedInputs);
        string hand = spell ? "spell" : "main_hand";
        NoteIgniteArt(player, skillId);
        var inputs = capturedInputs ?? SupportedHitInputsFor(player, skillId, weapon: weapon);
        var settings = inputs is null ? IgniteSettingsFrom([], hand, get, player)
            : IgniteWithTargetCondition(SupportedAilmentRowsFrom(inputs, hand, additionalIncreased), inputs, hand, get,
                additionalIncreased, player);
        var skill = SupportedSkill(player, skillId);
        return WithOverheat(player, skillId,
            WithIgniteSpread(WithControlledBlazeIgnite(settings, get, skillId, skill.Effect),
                playerStats, skill.Stats, spell, hand), inputs);
    }

    static MonsterIgnites.Settings WithControlledBlazeIgnite(MonsterIgnites.Settings settings,
        Func<uint, int> get, ushort skillId, int effect)
    {
        int per = get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinal);
        int damagePer = get(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinal);
        if (per <= 0 && damagePer == 0) return settings;
        return settings with
        {
            ControlledBlaze = new(skillId, effect, per,
                get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinalMaximum), damagePer,
                get(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinalMinimum))
        };
    }

    sealed record ControlledBlazeEvents(int Epoch)
    {
        public readonly Dictionary<(ushort Skill, int Effect), Queue<double>> BySkill = [];
    }

    static readonly RuleTable<Player, ControlledBlazeEvents> ControlledBlazeHistory = new();

    static Queue<double>? ControlledBlazeIgnitesLocked(Player player, MonsterIgnites.ControlledBlazeProfile profile,
        double now, bool record = false)
    {
        if (!ControlledBlazeHistory.TryGetValue(player, out var state) || state.Epoch != player.ProjectileEpoch)
        {
            if (!record) return null;
            ControlledBlazeHistory.AddOrUpdate(player, state = new(player.ProjectileEpoch));
        }
        var skill = (profile.SkillId, profile.Effect);
        if (!state.BySkill.TryGetValue(skill, out var count))
        {
            if (!record) return null;
            state.BySkill[skill] = count = new();
        }
        while (count.TryPeek(out double at) && at <= now - RecentEvents.WindowSeconds) count.Dequeue();
        if (record) count.Enqueue(now);
        return count;
    }

    static MonsterIgnites.Settings IgniteWithTargetCondition(List<(uint Stat, int Value)> rows, SupportedHitInputs inputs,
        string hand, Func<uint, int> get, long additionalIncreased = 0, Player? player = null) =>
        IgniteWithTargetCondition(rows, AilmentContext(inputs, hand), inputs.Raw, inputs.Conversion, inputs.Get, get,
            additionalIncreased, hand, player);

    static MonsterIgnites.Settings IgniteWithTargetCondition(List<(uint Stat, int Value)> rows,
        AilmentPanelStats.Context context, DamagePacket raw, DamageConversion conversion, Func<uint, int> damageStats,
        Func<uint, int> get, long additionalIncreased, string? hand = null, Player? player = null, bool usingOffHand = false)
    {
        hand ??= context.Hand;
        Func<uint, int> igniteStats = !context.Spell && context.WeaponStats is { } weaponStats
            && weaponStats.GetValueOrDefault(Stat.LocalHitsAlwaysInflictElementalAilments) != 0
            ? key => key == Stat.LocalHitsAlwaysInflictElementalAilments ? 1 : get(key)
            : get;
        var settings = IgniteSettingsFrom(rows, hand, igniteStats, player);
        if (context.Attack && hand == "main_hand" && !usingOffHand
            && context.WeaponStats?.GetValueOrDefault(Stat.UniqueIgniteChancePctWhenInMainHand) is > 0 and var chance)
            settings = settings with { Chance = (int)Math.Min(100, (long)settings.Chance + chance) };
        // Skysunder: "Ignites you inflict with this Weapon spread to other Enemies within 2.8 metres".
        if (context.Attack
            && context.WeaponStats?.GetValueOrDefault(Stat.LocalEmberglowIgniteProliferationRadius) is > 0 and var weaponSpread)
            settings = settings with { WeaponSpread = weaponSpread };
        int increasedAgainstChilled = get(Stat.IgniteDamagePlusPctVsChilledEnemies);
        if (settings.Seconds <= 0 || increasedAgainstChilled == 0) return settings;
        var chilled = AilmentPanelStats.Ignite(context, raw, conversion, damageStats,
            additionalIncreased + increasedAgainstChilled);
        return settings with { ChilledTarget = IgniteSettingsFrom(chilled, hand, get, player).Ranges };
    }

    static MonsterIgnites.Settings VoraciousFlame(MonsterIgnites.Settings settings, Func<uint, int> get)
    {
        if (get(Stat.KeystoneFirePurist) == 0) return settings;
        return settings.ScaleDamage(.75) with
        {
            Seconds = settings.Seconds / 4,
            Stacks = (int)Math.Min(int.MaxValue, (long)settings.Stacks + 1),
        };
    }

    /// <summary>The attacker's ignite proliferation radius in cells, the largest of its sources: Ignite Proliferation
    /// Support's, the gloves', the notable's, the flask's, the generic stat, the main hand's (attacks in that hand) and
    /// Elemental Proliferation's (virtual_elemental_status_effect_aura_radius, the larger of its two sources). The client
    /// has no virtual_ignite_proliferation_radius, so this follows the shock calculator's "largest source" rule (not
    /// verified for ignite).</summary>
    public static int IgniteProliferationRadius(Func<uint, int> get, string hand) => Math.Max(0, new[]
    {
        get(Stat.SupportIgniteProliferationRadius), get(Stat.IgniteProliferationRadius),
        get(Stat.GlovesIgniteProliferationRadius), get(Stat.PassiveNotableIgniteProliferationRadius),
        get(Stat.SpreadIgniteToNearbyEnemies) != 0 ? 15 : 0,
        get(Stat.FlaskIgniteProliferationRadius), hand == "main_hand" ? get(Stat.MainHandIgniteProliferationRadius) : 0,
        get(Stat.ElementalStatusEffectAuraRadius), get(Stat.ElementalistElementalStatusEffectAuraRadius),
    }.Max());

    /// <summary>Settings with their ignite's spread: <see cref="IgniteProliferationRadius"/> from the player's and the
    /// skill's stats, grown by the hit's area modifier as a chill's or shock's is (MonsterElementalAilments.SpreadRadius).
    /// </summary>
    public static MonsterIgnites.Settings WithIgniteSpread(MonsterIgnites.Settings settings,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? skill, bool spell, string hand) =>
        WithIgniteSpread(settings, player, skill, spell, hand, includeActorBaseArea: false);

    static MonsterIgnites.Settings WithIgniteSpread(MonsterIgnites.Settings settings,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? skill, bool spell, string hand,
        bool includeActorBaseArea)
    {
        if (settings.Seconds <= 0) return settings;
        int Player(uint key) => player.GetValueOrDefault(key);
        int Skill(uint name) => skill is not null && name is var key ? skill.GetValueOrDefault(key) : 0;
        settings = VoraciousFlame(settings, name => Player(name) + Skill(name));
        int radius = Math.Max(settings.WeaponSpread, IgniteProliferationRadius(name => Player(name) + Skill(name), hand));
        if (radius <= 0) return settings;
        double area = includeActorBaseArea ? SkillArea.Modifier(name => Player(name) + Skill(name), spell)
            : AilmentArea(Player, Skill, spell);
        return settings with { Spread = (int)Math.Floor(radius * Math.Floor(100 * Math.Sqrt(Math.Max(0, area))) / 100) };
    }

    /// <summary>How many distinct enemies in the area were ignited in the last four seconds.</summary>
    public static int RecentlyIgnitedCount(Player player, double now)
    {
        var set = player.Area.RecentlyIgnitedMonsters;
        if (set.Count == 0) return 0;
        double cutoff = now - 4;
        int count = 0;
        List<uint>? expired = null;
        foreach (uint id in set)
        {
            if (player.Area.Monsters.TryGetValue(id, out var m)
                && double.IsFinite(m.Ignites.LastApplied) && m.Ignites.LastApplied >= cutoff)
                count++;
            else
                (expired ??= []).Add(id);
        }
        if (expired is not null) foreach (uint id in expired) set.Remove(id);
        return count;
    }

    /// <summary>The default melee attack's ignite, as the ordinary bow or wand shot's (<c>ProjectileRanged</c>): the panel's
    /// main-hand rows from the weapon's raw packet and the character's conversion.</summary>
    public static MonsterIgnites.Settings DefaultAttackIgnite(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0, DamageConversion? conversion = null,
        int? accuracy = null, TargetStateEffects targetEffects = default)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        var sourceWeapon = weapon ?? WeaponFor(player);
        var context = new AilmentPanelStats.Context("main_hand", Spell: false, Melee: true)
        {
            WeaponStats = sourceWeapon.LocalSources,
            TargetIncreases = targetEffects.AilmentIncreases,
            IgniteIncreased = targetEffects.IgniteIncreased,
        };
        var raw = targetEffects.AddBaseTo(
            SupportedAttackDamage.Raw(sourceWeapon, Get, new(accuracy ?? PlayerAccuracy(player, playerStats)), melee: true),
            1.0, targetEffects.HasAddedBase ? AddedDamageTarget(Get) : null);
        var damageConversion = targetEffects.ApplyConversionGain(conversion ?? SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(playerStats, Stats, attack: true), sourceWeapon, Get));
        var rows = AilmentPanelStats.Compute(context, raw, damageConversion, Get, additionalIncreased);
        return WithIgniteSpread(IgniteWithTargetCondition(rows, context, raw, damageConversion, Get, Get, additionalIncreased,
            player: player, usingOffHand: sourceWeapon.OffHand), playerStats, null, spell: false, "main_hand");
    }

    // Called under the combat lock at an accepted hit that dealt fire damage, a killing one included (a shattered
    // monster's is kill credit alone): the hit's ignite (MonsterIgnites.TryApply, its duration less by the target's
    // base_self_ignite_duration_-%), and the packets of the monster's ignited buff, or null when it did not ignite.
    public static List<byte[]>? IgniteOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool playerIgnite = true) =>
        IgniteOnHitLocked(player, id, target, settings, critical, now, default(AttackAilmentGains), playerIgnite);

    public static List<byte[]>? IgniteOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, AttackAilmentGains attackGains,
        bool playerIgnite = true) =>
        IgniteOnHitLocked(player, id, target, settings, critical, now, attackGains, out _, playerIgnite);

    // The hit's ignite against this target: its chilled ranges, the chance against cursed enemies, and the target's own
    // ignite duration and chance to be ignited.
    static MonsterIgnites.Settings IgniteAgainst(Player player, SpawnedMonster target, MonsterIgnites.Settings settings, double now,
        bool playerIgnite, IReadOnlyDictionary<uint, int>? playerStats, IReadOnlyDictionary<uint, int>? skillStats, bool? cursedBeforeHit)
    {
        if (settings.ChilledTarget is { } chilled && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            settings = settings.WithRanges(chilled);
        if (playerIgnite && (cursedBeforeHit ?? (target.HasCurses && target.Curses.HasActive(now))))
        {
            var stats = playerStats ?? StatSourceValues(player);
            long extraChance = (long)stats.GetValueOrDefault(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies)
                + (skillStats?.GetValueOrDefault(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) ?? 0);
            if (extraChance != 0)
                settings = settings with { Chance = ActorScale.Saturate((long)settings.Chance + extraChance) };
        }
        var e = target.Effects;
        return settings with
        {
            Seconds = settings.Seconds * MonsterIgnites.SelfDuration(name => e[name]),
            Chance = ActorScale.Saturate((long)settings.Chance + e[Stat.ChanceToBeIgnitedPct]),
            CriticalNeedsIgniteChance = settings.CriticalNeedsIgniteChance || e[Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments] != 0,
        };
    }

    static long CriticalAilmentAvoidance(MonsterModEffects e, bool critical) =>
        critical ? Math.Max(0, e[Stat.AvoidAilmentsPctFromCrit]) : 0;

    static int AvoidIgnitePct(MonsterModEffects e, bool critical = false) =>
        ActorScale.Saturate(CriticalAilmentAvoidance(e, critical) + e[Stat.AvoidIgnitePct]
            + e[Stat.BaseAvoidIgnitePct] + e[Stat.AvoidAllElementalStatusPct]);

    static bool CannotBeIgnited(MonsterModEffects e) =>
        PlayerElementalAilments.Immune(PlayerElementalAilments.Kind.Ignite, key => e[key]);

    // A lethal hit still ignites the monster, as any hit does: the corpse keeps the ignite (the next burn tick moves it to
    // MonsterIgnites' corpse list and marks DiedBurning), so it proliferates from the corpse, the kill counts as an ignited
    // enemy's ("Ignited Enemies you Kill Explode") and the on-ignite effects run.
    static void KillIgnitedLocked(Player player, SpawnedMonster target, MonsterIgnites.Settings settings, bool critical, double now,
        bool playerIgnite = true, IReadOnlyDictionary<uint, int>? playerStats = null,
        IReadOnlyDictionary<uint, int>? skillStats = null, bool? cursedBeforeHit = null)
    {
        if (target.Invulnerable || target.Ignites.DiedBurning) return;
        IgniteOnHitLocked(player, MonsterIdOf(player, target), target, settings, critical, now, default, out _,
            playerIgnite, ownIgnite: playerIgnite, playerStats, skillStats, cursedBeforeHit);
    }

    // A killing hit that shattered its monster leaves no corpse to burn or spread from, but an ignite it would have
    // inflicted still makes it an ignited kill (MonsterIgnites.DiedBurning: KillRecovery, KillExplosions).
    static void CreditShatteredIgniteLocked(Player player, SpawnedMonster target, MonsterIgnites.Settings settings,
        bool critical, double now, bool playerIgnite, IReadOnlyDictionary<uint, int>? playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool? cursedBeforeHit, bool ailmentOwned)
    {
        if (target.Ignites.DiedBurning) return;
        settings = IgniteAgainst(player, target, settings, now, playerIgnite, playerStats, skillStats, cursedBeforeHit);
        var e = target.Effects;
        bool igniteCrit = critical && !settings.NeverFromCrit;
        if (target.Ignites.KilledBy(settings, critical, AvoidIgnitePct(e, igniteCrit), CannotBeIgnited(e), player.IgniteRandom) && playerIgnite)
        {
            double until = now + settings.Seconds / target.Ignites.ExpiryRate;
            if (!settings.KillCreditOnly)
                InflictedLocked(player, target, AilmentType.Ignite, until, countAsInflicted: true,
                    playerStats: playerStats, wasNotChilledBefore: PreHitNotChilledLocked(target, now),
                    ownAilment: ailmentOwned, appliedAt: now);
            else
                target.MarkSource(player.Id, InflictedKeys[(int)AilmentType.Ignite], until);
        }
    }

    static List<byte[]>? IgniteOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, AttackAilmentGains attackGains,
        out double igniteDps, bool playerIgnite = true, bool ownIgnite = true,
        IReadOnlyDictionary<uint, int>? playerStats = null, IReadOnlyDictionary<uint, int>? skillStats = null,
        bool? cursedBeforeHit = null, bool ailmentOwned = true, bool spreadsOnKill = true)
    {
        igniteDps = 0;
        if (target.Invulnerable || target.NonTargetable) return null;
        if (target.Ailments.Shattered)
        {
            CreditShatteredIgniteLocked(player, target, settings, critical, now, playerIgnite, playerStats, skillStats,
                cursedBeforeHit, ailmentOwned);
            return null;
        }
        settings = IgniteAgainst(player, target, settings, now, playerIgnite, playerStats, skillStats, cursedBeforeHit);
        var e = target.Effects;
        var controlledBlaze = playerIgnite && ownIgnite && target.Hostile ? settings.ControlledBlaze : null;
        if (controlledBlaze is { } blaze && ControlledBlazeIgnitesLocked(player, blaze, now)?.Count is > 0 and int recent)
            settings = settings.ScaleDamage(ControlledBlazeIgniteFactor(blaze.IgnitePer, blaze.IgniteCap, recent)
                * ControlledBlazeDamageFactor(blaze.DamagePer, blaze.DamageFloor, recent));
        double freshRecovery = playerIgnite && ownIgnite ? LifeOnFreshIgnite(player, target, now) : 0;
        int flaskIgnitedTaken = playerIgnite ? UtilityFlaskStat(player, UtilityFlasks.IgnitedDuringEffectTakenStat) : 0;
        bool maledictionIgnite = playerIgnite
            && (UtilityFlaskStat(player, UtilityFlasks.IgnitedDuringEffectMaledictionStat) != 0
                || ((playerStats?.GetValueOrDefault(Stat.IgnitedEnemiesHaveMalediction) ?? 0) != 0));
        bool igniteCrit = critical && !settings.NeverFromCrit;
        bool killed = target.Dead || target.Life == 0;
        double burning = killed ? target.Ignites.StrongestDamagePerSecond(now) : 0;
        if (!target.Ignites.TryApply(settings, critical, now,
                AvoidIgnitePct(e, igniteCrit), CannotBeIgnited(e), player.IgniteRandom,
                flaskIgnitedTaken, out igniteDps,
                player, malediction: maledictionIgnite)) return null;
        player.Area.ActiveIgniteMonsters.Add(id);
        player.Area.RecentlyIgnitedMonsters.Add(id);
        if (playerIgnite)
            target.Ignites.SetLastPhysicalConversion(PlayerStat(player, Stat.EnemiesIgnitedByYouHavePhysicalDamagePctConvertedToFire));
        if (controlledBlaze is not null) ControlledBlazeIgnitesLocked(player, controlledBlaze, now, record: true);
        if (!settings.KillCreditOnly)
        {
            target.Ignites.SetLastOwnAilment(ailmentOwned);
            InflictedLocked(player, target, AilmentType.Ignite, now + settings.Seconds / target.Ignites.ExpiryRate,
                countAsInflicted: true, playerStats: playerStats, wasNotChilledBefore: PreHitNotChilledLocked(target, now),
                ownAilment: ailmentOwned);
        }
        ApplyIgniteFirePenaltyLocked(target, settings, now);
        if (target.Hostile && settings.PreventsWitherExpiry)
            ExtendWitherThroughIgniteLocked(target, now, now + settings.Seconds / target.Ignites.ExpiryRate);
        // The kill already spread what the monster burned with (ShockOnKillLocked): the killing hit's own ignite if stronger.
        // spreadsOnKill false: a minion's hit, whose kill spreads nothing.
        if (killed && spreadsOnKill && !settings.KillCreditOnly && target.Hostile && target.Ignites.StrongestDamagePerSecond(now) > burning)
            IgniteOnKillProliferateLocked(player, target, playerStats ?? StatSourceValues(player), now, ownAilment: ailmentOwned);
        if (playerIgnite && target.Hostile)
        {
            AlchemistGroundOnAilmentLocked(player, target, DamageType.Fire, now);
            player.RecentEvents.Record(StatConditions.IgnitedEnemy, now);
            if (ownIgnite)
            {
                var ownStats = playerStats ?? StatSourceValues(player);
                if (ownStats.GetValueOrDefault(Stat.KeystoneSharedSuffering) != 0)
                    player.ElementalAilments.Remove(now, PlayerElementalAilments.Kind.Ignite);
                OnUniqueKeystoneIgniteLocked(player, ownStats, now);
                ApplyPolaricAshOnIgniteLocked(player, target, now);
                int leech = UtilityFlaskStat(player, Stat.LifeLeechExpectedIgniteDamagePermyriad);
                if (leech > 0 && player.PlayerLife > 0 && target.Effects[Stat.CannotHaveLifeLeechedFrom] == 0
                    && target.Effects[Stat.MapMonstersCannotBeLeechedFrom] == 0)
                    LeechFromOwnedDamageLocked(player, target,
                        igniteDps * settings.Seconds * leech / (target.Ignites.ExpiryRate * 10_000d), now);
            }
            if (maledictionIgnite) PresentMaledictionLocked(player, id, target, now);
            RecoverLifeOnIgniteLocked(player, freshRecovery, includeExisting: true);
            HerEmbraceOnIgniteLocked(player, now);
            if (ownIgnite)
            {
                RecordUnboundFuryIgniteLocked(player, now);
                DraugurflameOnIgniteLocked(player, now, igniteDps, playerStats);
            }
            GainFromAttackAilmentLocked(player, attackGains.IgniteFrenzy, ChargeType.Frenzy, FrenzyOnAttackIgnite);
            if (ownIgnite && player.PlayerLife > 0
                && PlayerStatValues(player).GetValueOrDefault(Stat.FireDamageTakenWhenEnemyIgnited) is int fireSelfDamage and > 0)
                ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Fire, fireSelfDamage, fireSelfDamage), now,
                    "death from Eye of Innocence self-damage");
            if (ownIgnite)
                ReflectIgniteToSelfLocked(player, igniteDps, settings.Seconds, now, playerStats, AreaRng(player));
        }
        ShowDotBuffLocked(player, id, target.Ignites, IgnitedBuffRow, now);
        return [];
    }

    static double LifeOnFreshIgnite(Player player, SpawnedMonster target, double now)
    {
        if (!target.Hostile || target.Ignites.BurningAt(now)) return 0;
        var stats = StatSourceValues(player);
        int percent = stats.GetValueOrDefault(Stat.RecoverPctLifeWhenYouIgniteANonIgnitedEnemy);
        return percent > 0 && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)
            ? player.PlayerMaxLife * (double)percent / 100 : 0;
    }

    // Called only after the target accepted an ignite.
    static void RecoverLifeOnIgniteLocked(Player player, double extra, bool includeExisting)
    {
        if (player.PlayerLife == 0 || !includeExisting && extra <= 0) return;
        var session = LeechOf(player);
        double amount = extra + (includeExisting ? session.LifeOnIgnite : 0);
        if (amount <= 0) return;
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, amount,
            ref session.LifeInstantCarry, minimum: 1);
        session.InstantLifeChanged |= player.PlayerLife != before;
    }

    static void ApplyIgniteFirePenaltyLocked(SpawnedMonster target, MonsterIgnites.Settings settings, double now)
    {
        if (settings.FireExposure >= 0) return;
        double until = now + settings.Seconds;
        var key = (DamageType.Fire, settings.FireExposure);
        target.Exposures[key] = Math.Max(target.Exposures.GetValueOrDefault(key, double.NegativeInfinity), until);
        target.ExposureUntil[0] = Math.Max(target.ExposureUntil[0], until);
        target.PresentationChanged?.Invoke();
    }

    public static string IgnitedLog(uint id, SpawnedMonster target, bool critical, double now) =>
        $"monster 0x{id:x} ({target.Label}) ignited{(critical ? " by a critical hit" : "")} for {target.Ignites.Until - now:0.##} s, {target.Ignites.PerSecond(now):0.#}/s"
        + (target.Ignites.SpreadRadius > 0 ? $", spreads {target.Ignites.SpreadRadius} cells" : "");

    public static void IgniteOnHitLocked(ProjectileSession session, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool playerIgnite = true) =>
        IgniteOnHitLocked(session, id, target, settings, critical, now, default(AttackAilmentGains), playerIgnite);

    public static void IgniteOnHitLocked(ProjectileSession session, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, AttackAilmentGains attackGains,
        bool playerIgnite = true) =>
        IgniteOnHitLocked(session, id, target, settings, critical, now, attackGains, playerIgnite, ownIgnite: true);

    static void IgniteOnHitLocked(ProjectileSession session, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, AttackAilmentGains attackGains,
        bool playerIgnite, bool ownIgnite,
        IReadOnlyDictionary<uint, int>? playerStats = null, IReadOnlyDictionary<uint, int>? skillStats = null,
        bool? cursedBeforeHit = null, bool ailmentOwned = true)
    {
        // The log is built only for a hit that ignited: formatting it for every hit of an explosion was its own cost.
        if (IgniteOnHitLocked(session.Player, id, target, settings, critical, now, attackGains, out _,
            playerIgnite, ownIgnite, playerStats, skillStats, cursedBeforeHit, ailmentOwned) is { Count: > 0 } packets)
            QueueDotBuff(session, packets, IgnitedLog(id, target, critical, now));
    }

    // Queues a projectile hit's ignited or bleeding buff packets on its session, the log on the last.
    static void QueueDotBuff(ProjectileSession session, List<byte[]>? packets, string log)
    {
        for (int i = 0; i < packets?.Count; i++)
            session.Packet(packets[i], i < packets.Count - 1 ? null : log);
    }

    // Sends a hit's ignited or bleeding buff packets (IgniteOnHitLocked, BleedOnHitLocked) after the lock.
    static async Task SendDotBuff(Player player, List<byte[]>? packets,
        string log)
    {
        if (packets is null) return;
        for (int i = 0; i < packets.Count; i++)
            await Send(player, packets[i], i < packets.Count - 1 ? null : "0x01c1 " + log);
    }

    // One tick of the ignited monsters (the area's monster damage over time): the strongest ignite's fire damage through the monster's
    // resistance and damage taken (MonsterDotTaken), the buff off when the last ignite ends, and kills, as Righteous
    // Fire's burn (BurnAround) commits them. They burn on while the player is dead (the kill then gives no experience,
    // MonsterKilled).
    static void RefreshMonsterIgnitesLocked(SpawnedMonster monster, double now)
    {
        var ignites = monster.Ignites;
        if (!ignites.IgnitedAt(now)) return;
        AccrueIgniteLocked(monster, now);
        if (!ignites.Refresh(now)) return;
        Extend(InflictedKeys[(int)AilmentType.Ignite], own: false);
        Extend(OwnInflictedKeys[(int)AilmentType.Ignite], own: true);

        void Extend(string key, bool own)
        {
            foreach (var (source, until) in monster.SourceMarks(key))
                if (until > now && monster.SourceMarked(source, key, now))
                    monster.MarkSource(source, key, now, ignites.AppliedUntil(source, now, own));
        }
    }

    internal static void SettleMovingIgnite(SpawnedMonster monster, double now)
    {
        var defense = Derived(monster.Effects);
        if (defense.MovingFire != 0 || defense.StationaryElemental != 0
            || monster.Ignites.HasTakenAsChaos && defense.ChaosResStationary != 0)
            AccrueIgniteLocked(monster, now);
    }

    static void AccrueIgniteLocked(SpawnedMonster monster, double now)
    {
        var ignites = monster.Ignites;
        if (!ignites.Burning) return;
        ignites.TrackSkills = GameEvents.MonsterDamageOverTime.Any;
        if (MonsterDotTakenBoundaries(monster, ignites.AccruedThrough, now) is { } cuts)
            foreach (double boundary in cuts)
            {
                double at = Math.BitDecrement(boundary);
                ignites.Accrue(boundary, MonsterDotTaken(monster, DamageType.Fire, at),
                    chaosFactor: ignites.HasTakenAsChaos ? MonsterDotTaken(monster, DamageType.Chaos, at) : 0);
            }
        double sample = Math.BitDecrement(now);
        ignites.Accrue(now, MonsterDotTaken(monster, DamageType.Fire, sample),
            chaosFactor: ignites.HasTakenAsChaos ? MonsterDotTaken(monster, DamageType.Chaos, sample) : 0);
    }

    public static Task BurnIgnited(Player player) =>
        TickStrongestDots(player, player.Area.ActiveIgniteMonsters, m => m.Ignites, (m, now) => MonsterDotTaken(m, DamageType.Fire, now),
            "burnt to death by ignite", DamageType.Fire, beforeAdvance: SettleBleedingBeforeIgniteExpiry,
            chaosFactor: (m, now) => MonsterDotTaken(m, DamageType.Chaos, now), kind: "ignite");

    static readonly List<(Player? Owner, string? Skill, int Damage)> NoDotParts = [];

    // One tick of a strongest-only set (ignites, bleeds: <paramref name="of"/>), <paramref name="factor"/> the monster's
    // mitigation of it, <paramref name="aggravated"/> the strongest aggravated bleed's extra share (MonsterIgnites.Advance).
    // <paramref name="kind"/> labels the damage report: "ignite" and "bleed" name the skills whose instances dealt the
    // tick;
    // any other set is a fixed effect ("dot") named <paramref name="skill"/>.
    static async Task TickStrongestDots(Player player, HashSet<uint> activeSet,
        Func<SpawnedMonster, MonsterIgnites> of, Func<SpawnedMonster, double, double> factor, string died, DamageType type,
        Func<SpawnedMonster, double, double>? aggravated = null, Action<SpawnedMonster, double>? settle = null,
        Action<SpawnedMonster, double>? beforeAdvance = null, Func<SpawnedMonster, double, double>? chaosFactor = null,
        string kind = "dot", string? skill = null)
    {
        if (activeSet.Count == 0) return;
        bool observed = GameEvents.MonsterDamageOverTime.Any;
        bool perInstance = kind is "ignite" or "bleed";
        List<(Player? Owner, string? Skill, int Damage)>? parts = observed ? [] : null;
        InstanceState? instance;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, bool HasSource, Player? Owner)>();
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || activeSet.Count == 0) return;
            instance = player.Instance;
            double now = ProjectileWorldTime(player);
            List<uint>? done = null;
            List<uint>? proliferatedIgnites = null;
            bool deferIgniteAdd = ReferenceEquals(activeSet, player.Area.ActiveIgniteMonsters);
            foreach (uint id in activeSet)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var m)) { (done ??= []).Add(id); continue; }
                if (OwnedGolemActor(player, id, m) || m.IsAlliedCompanion) { (done ??= []).Add(id); continue; }
                var set = of(m);
                if (set.Idle) { (done ??= []).Add(id); continue; }
                set.TrackSkills = observed && perInstance;
                if (m.NonTargetable)
                {
                    set.ExpireWithoutDamage(now);
                    if (!set.Burning) EndDotBuffLocked(player, id, set);
                    if (set.Idle) (done ??= []).Add(id);
                    continue;
                }
                int damage = 0, chaosDamage = 0;
                int chaosBypassPct = 100;
                if (m.Dead || m.Life == 0) set.Clear();
                else
                {
                    double sample = now > set.AccruedThrough ? Math.BitDecrement(now) : now;
                    if (settle is not null) settle(m, now);
                    else if (MonsterDotTakenBoundaries(m, set.AccruedThrough, now) is { } cuts)
                        foreach (double boundary in cuts)
                        {
                            double at = Math.BitDecrement(boundary);
                            if (chaosFactor is not null)
                                set.Accrue(boundary, factor(m, at), chaosFactor: set.HasTakenAsChaos ? chaosFactor(m, at) : 0);
                            else
                                set.Accrue(boundary, factor(m, at));
                        }
                    beforeAdvance?.Invoke(m, now);
                    var projection = MonsterDotProjection(m, type);
                    double primary = factor(m, sample);
                    double secondary = chaosFactor is not null && set.HasTakenAsChaos && !projection.IgnoreSecondary
                        ? chaosFactor(m, sample) : 0;
                    damage = set.Advance(now, primary, secondary, aggravated?.Invoke(m, sample) ?? 0,
                        out chaosDamage, out _, projection);
                    if (type == DamageType.Chaos) chaosDamage = damage;
                    chaosBypassPct = projection.SecondaryBypass;
                }
                if (parts is not null && damage > 0)
                {
                    if (perInstance) set.TakeShares(damage, parts);
                    else { parts.Clear(); parts.Add((null, skill, damage)); }
                }
                if (!set.Burning) EndDotBuffLocked(player, id, set);
                if (set.Idle) (done ??= []).Add(id);
                var spreadOwner = set.TakeDamageSpreadOwner();
                if (damage == 0) continue;
                uint lifeBefore = m.Life;
                uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, m);
                int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, chaosDamage, AreaTime(player));
                bool stageStarts = false;
                var owner = spreadOwner is null ? player : DotOwner(player, spreadOwner);
                if (lifeDamage > 0)
                    (m.Life, stageStarts) = owner is null ? TakeAreaDamageLocked(player.Area, m, lifeDamage, now)
                        : TakeOwnerDamageLocked(owner, m, lifeDamage);
                if (!m.EntranceGrace) m.Aggro = m.Life > 0;
                if (m.Life == 0)
                {
                    if (spreadOwner is not null) m.LastHitBy = owner;
                    CommitDotDeathLocked(player.Area, id, m, set.DamageLootAt, set.DamageLoot);
                    if (owner is not null) CollectVaalSoulAtDeathLocked(owner, m);
                    else CollectPartyVaalSoulsAtDeathLocked(player, m, spreadOwner);
                    EndDotBuffLocked(player, id, set);
                    TryProliferateIgniteOnDotKillLocked(player, owner, m, now, set.DamageLootAt, deferIgniteAdd, ref proliferatedIgnites);
                    set.Clear(burnt: true);
                    (done ??= []).Add(id);
                }
                // The set's own type: the report splits off the chaos share itself (all chaos reads as chaos).
                ReportMonsterDotPartsLocked(owner ?? player, id, m, type,
                    damage, lifeBefore, shieldBefore, now, kind, parts ?? NoDotParts, chaosDamage, chaosBypassPct);
                hits.Add((id, m, m.Life, spreadOwner is not null, owner));
                if (stageStarts) CommitBossStage(player, id, m, now);
            }
            if (done is not null) foreach (uint id in done) activeSet.Remove(id);
            if (proliferatedIgnites is not null)
                foreach (uint id in proliferatedIgnites) player.Area.ActiveIgniteMonsters.Add(id);
        }
        foreach (var (id, m, life, hasSource, owner) in hits)
        {
            if (life == 0)
            {
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
                EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
            }
            if (life == 0 && DotDeathKind(m, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                        orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u),
                    $"0x01b1 monster 0x{id:x} ({m.Label}) {died}");
            else
                Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) {died}" : null);
            if (life != 0) continue;
            if (hasSource) await FinishIgniteKill(player, instance, owner, id, m);
            else await DotKilled(player, id, m);
        }
    }
}
