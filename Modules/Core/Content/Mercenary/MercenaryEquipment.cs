using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Mercenary;

/// <summary>Rolled equipment, inventory placement mapping, exact <c>CanMercenaryEquipItem</c> (<c>0x142480d70</c>)
/// validation, visual reconstruction, and live stat computation for mercenaries.</summary>
public static class MercenaryEquipment
{
    public sealed record Worn(byte Slot, Item Item, VisibleItem Look);

    /// <summary>Computed local stats for one equipped weapon (base phys, local flat/increased/quality, attack time, crit, range).</summary>
    public sealed record WeaponHand(
        DamagePacket LocalDamage,
        int AttackMs,
        int BaseCritPermyriad,
        int Range,
        string ItemClass,
        bool IsBow,
        bool IsWand,
        bool IsMelee,
        bool IsTwoHand)
    {
        public IReadOnlyDictionary<uint, int>? LocalStats { get; init; }
    }

    /// <summary>Resolved weapon, shield, and quiver loadout for a mercenary.</summary>
    public sealed record EquippedWeapons(
        WeaponHand? MainHand,
        WeaponHand? OffHand,
        bool HasShield,
        bool HasQuiver,
        bool IsDualWielding,
        int ShieldArmour,
        int ShieldEvasion,
        int ShieldEnergyShield)
    {
        public EquippedWeapons(WeaponHand? mainHand, WeaponHand? offHand, bool hasShield, bool hasQuiver, bool isDualWielding)
            : this(mainHand, offHand, hasShield, hasQuiver, isDualWielding, 0, 0, 0) { }

        public static readonly EquippedWeapons None = new(null, null, false, false, false);
    }

    [Flags]
    internal enum Presence { None = 0, Unique = 1, Pinnacle = 2 }

    // Only events recorded for this actor have a known truth value. The owner is never the subject.
    static readonly HashSet<string> KnownEvents =
    [
        StatConditions.UsedFireSkill, StatConditions.UsedColdSkill, StatConditions.UsedMovementSkill,
        StatConditions.UsedDash, StatConditions.UsedWarcry, StatConditions.UsedVaalSkill,
        StatConditions.HitEnemy, StatConditions.HitUniqueEnemy, StatConditions.Crit, StatConditions.Crit8Seconds,
        StatConditions.NonCrit, StatConditions.KilledEnemy, StatConditions.KilledCursedEnemy, StatConditions.BeenHit,
        StatConditions.Blocked, StatConditions.BlockedAttack, StatConditions.BlockedSpell, StatConditions.SuppressedSpell,
        StatConditions.TakenDamage, StatConditions.TakenSpellDamage, StatConditions.TakenSavageHit,
        StatConditions.GainedPowerCharge, StatConditions.GainedFrenzyCharge,
        StatConditions.BeenFrozen, StatConditions.BeenShocked, StatConditions.BeenIgnited, StatConditions.FrozeEnemy,
        StatConditions.ShockedEnemy, StatConditions.IgnitedEnemy, StatConditions.StunnedEnemy,
    ];
    static readonly IReadOnlySet<string> NoEvents = new HashSet<string>();

    [Flags]
    internal enum Wearer
    {
        Fortified = 1024, MaximumFortification = 2048,
        LifeLeech = 4096, ShieldLeech = 8192, Leech = LifeLeech | ShieldLeech,
        None = 0, Bleeding = 1, Poisoned = 2, Ignited = 4, Chilled = 8, Frozen = 16, Shocked = 32,
        Cursed = 64, Moving = 128, LowLife = 256, FullLife = 512,
    }

    static readonly (string Flag, Wearer Mask, bool Absent)[] WearerFlags =
    [
        ("_while_leeching", Wearer.Leech, false), ("_while_life_leeching", Wearer.LifeLeech, false),
        ("_while_es_leeching", Wearer.ShieldLeech, false), ("_while_energy_shield_leeching", Wearer.ShieldLeech, false),
        ("_while_leeching_energy_shield", Wearer.ShieldLeech, false),
        ("_while_moving", Wearer.Moving, false), ("_while_stationary", Wearer.Moving, true),
        ("_while_not_moving", Wearer.Moving, true),
        ("_while_bleeding", Wearer.Bleeding, false), ("_while_poisoned", Wearer.Poisoned, false),
        ("_while_ignited", Wearer.Ignited, false), ("_while_you_are_ignited", Wearer.Ignited, false),
        ("_while_chilled", Wearer.Chilled, false), ("_while_frozen", Wearer.Frozen, false),
        ("_while_chilled_or_frozen", Wearer.Chilled | Wearer.Frozen, false),
        ("_while_shocked", Wearer.Shocked, false), ("_while_cursed", Wearer.Cursed, false),
        ("_while_not_cursed", Wearer.Cursed, true),
        ("_while_not_ignited_frozen_shocked", Wearer.Ignited | Wearer.Frozen | Wearer.Shocked, true),
    ];

    internal static Wearer ReadWearer(SpawnedMonster m, double now, Wearer watch = ~Wearer.None)
    {
        Wearer state = Wearer.None;
        bool Needs(Wearer mask) => (watch & mask) != 0;
        if (Needs(Wearer.Fortified | Wearer.MaximumFortification))
        {
            var stacks = global::Game.EnemyFortificationAt(m, now);
            if (stacks.Current > 0)
            {
                state |= Wearer.Fortified;
                if (stacks.Maximum > 0 && stacks.Current >= stacks.Maximum) state |= Wearer.MaximumFortification;
            }
            state &= watch;
        }
        if (Needs(Wearer.Bleeding) && m.Bleeds.BurningAt(now)) state |= Wearer.Bleeding;
        if (Needs(Wearer.Poisoned) && m.Poisons.Stacks(now) > 0) state |= Wearer.Poisoned;
        if (Needs(Wearer.Ignited) && m.Ignites.IgnitedAt(now)) state |= Wearer.Ignited;
        if (Needs(Wearer.Chilled) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0) state |= Wearer.Chilled;
        if (Needs(Wearer.Frozen) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0) state |= Wearer.Frozen;
        if (Needs(Wearer.Shocked) && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0) state |= Wearer.Shocked;
        if (Needs(Wearer.Cursed) && m.HasCurses && m.Curses.HasActive(now)) state |= Wearer.Cursed;
        if (Needs(Wearer.Moving) && m.Walk.Moving(now)) state |= Wearer.Moving;
        if (Needs(Wearer.LowLife) && global::Game.MonsterOnLowLife(m)) state |= Wearer.LowLife;
        if (Needs(Wearer.FullLife) && !m.Dead && CountsAsFullLife(m.Life, m.MaxLife, m.Effects.Stats))
            state |= Wearer.FullLife;
        return state & watch;
    }

    static bool TryKnownRecentEvent(string name, out string key)
    {
        if (name.Contains("recently", StringComparison.Ordinal)
            && StatConditions.TryRecentEvent(name, out key, out _) && KnownEvents.Contains(key))
            return true;
        if (name.EndsWith("crit_in_past_8_seconds", StringComparison.Ordinal))
        {
            key = StatConditions.Crit8Seconds;
            return true;
        }
        if (name == "enchantment_critical_strike_chance_+%_if_you_havent_crit_for_4_seconds")
        {
            key = StatConditions.Crit;
            return true;
        }
        if (name == "movement_velocity_while_not_hit_+%")
        {
            key = StatConditions.BeenHit;
            return true;
        }
        key = "";
        return false;
    }

    // Most conditions resolve while summing each item. Recent-event rolls also need a list of
    // dependencies to refresh on expiry. Keep per-contact defences on their precise clock.
    static string[] ApplyItemRolls(Dictionary<uint, int> stats, Dictionary<uint, int> rolls, StatConditions.Subject subject,
        IReadOnlySet<string>? recent, Wearer wearer, out Wearer watched)
    {
        watched = Wearer.None;
        HashSet<string>? keys = null;
        void Add(uint stat, int value) => stats[stat] = ActorScale.Saturate((long)stats.GetValueOrDefault(stat) + value);
        var current = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (flag, mask, absent) in WearerFlags)
            current[flag] = ((wearer & mask) != 0) != absent;
        var live = subject with { Flags = current };
        subject = subject with { Recent = recent, KnownRecent = KnownEvents };
        foreach (var (id, value) in rolls)
        {
            if (recent is not null && value != 0 && id is not (Stat.XArmourIfYouHaveBlockedRecently
                or Stat.AttackBlockPctIfBlockedASpellRecently or Stat.SpellBlockPctIfBlockedAnAttackRecently
                or Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently
                or Stat.ArmourWhileStationary or Stat.ArmourPlusPctWhileStationary
                or Stat.PhysicalDamageReductionRatingPctWhileNotMoving
                or Stat.EvasionRatingPlusPctWhileMoving or Stat.EvasionRatingPlusPctWhileStationary))
            {
                // Luminary reads spell block and flat regen at contact or recovery time.
                // Only fold rolls whose consumers need the live equipment totals.
                uint lifeTarget = id switch
                {
                    Stat.DamagePlusPctWhenOnLowLife => Stat.DamagePlusPct,
                    Stat.CastSpeedPlusPctWhenOnLowLife => Stat.CastSpeedPlusPct,
                    Stat.CastSpeedPlusPctWhenOnFullLife => Stat.CastSpeedPlusPct,
                    Stat.AttackSpeedPlusPctWhenOnLowLife => Stat.AttackSpeedPlusPct,
                    Stat.ElementalResistancePctWhenOnLowLife => Stat.BaseResistAllElementsPct,
                    Stat.CannotBeStunnedWhenOnLowLife => Stat.BaseCannotBeStunned,
                    Stat.AvoidIgnitePctWhenOnLowLife => Stat.BaseAvoidIgnitePct,
                    Stat.AccuracyRatingPlusPctWhenOnLowLife => Stat.AccuracyRatingPlusPct,
                    Stat.EnergyShieldRegenerationRatePerMinutePctWhileOnLowLife => Stat.BaseEnergyShieldRegenerationRatePerMinutePct,
                    Stat.MinimumEnduranceChargesWhileOnLowLifePlus => Stat.BaseMinimumEnduranceCharges,
                    Stat.MinimumPowerChargesWhileOnLowLifePlus => Stat.BaseMinimumPowerCharges,
                    _ => 0,
                };
                if (lifeTarget != 0)
                {
                    var threshold = id == Stat.CastSpeedPlusPctWhenOnFullLife ? Wearer.FullLife : Wearer.LowLife;
                    watched |= threshold;
                    if ((wearer & threshold) != 0) Add(lifeTarget, value);
                    continue;
                }
                string name = Stats.Name(id);
                bool resolved = false;
                if (id is Stat.DamagePlusPctPerShock or Stat.MovementVelocityPlusPctPerShock)
                    watched |= Wearer.Shocked;
                else if (name.Contains("_while_", StringComparison.Ordinal))
                {
                    foreach (var (flag, mask, _) in WearerFlags)
                    {
                        if (!name.EndsWith(flag, StringComparison.Ordinal)) continue;
                        if (StatConditions.FoldAll(name, Stats.Has, live) is { Count: > 0 } outputs
                            && StatConditions.Of(name, live) is StatConditions.State.Holds or StatConditions.State.Fails)
                        {
                            watched |= mask;
                            if (current[flag])
                                foreach (var output in outputs)
                                {
                                    // Combat reads the base inputs, before armour and mitigation caps.
                                    uint target = Stat.Of(output) switch
                                    {
                                        Stat.CannotBeStunned => Stat.BaseCannotBeStunned,
                                        Stat.AdditionalPhysicalDamageReductionPct => Stat.BaseAdditionalPhysicalDamageReductionPct,
                                        Stat.PhysicalDamageReductionRating => Stat.BasePhysicalDamageReductionRating,
                                        var stat => stat,
                                    };
                                    Add(target, StatConditions.ValueForFold(name, value));
                                }
                            resolved = true;
                        }
                        break;
                    }
                }
                if (resolved) continue;
                // Keep the original roll until we know which stack transitions to watch.
                uint fortifiedTarget = id switch
                {
                    Stat.AttackSpeedWhileFortifiedPlusPct => Stat.AttackSpeedPlusPct,
                    Stat.MovementSpeedPlusPctWhileFortified => Stat.BaseMovementVelocityPlusPct,
                    Stat.GainOnslaughtWhileYouHaveFortify or Stat.MeleePhysicalDamagePlusPctPer10StrengthWhileFortified => id,
                    Stat.AreaOfEffectPlusPctWhileFortified => Stat.BaseSkillAreaOfEffectPlusPct,
                    Stat.MeleeWeaponRangePlusWhileFortified => Stat.MeleeWeaponRangePlus,
                    Stat.ArmourAndEvasionRatingPlusWhileFortified or Stat.ArmourPlusWhileYouHaveFortify => Stat.BasePhysicalDamageReductionRating,
                    Stat.AttackAndCastSpeedPlusPctWhileYouHaveFortify => Stat.AttackAndCastSpeedPlusPct,
                    _ => 0,
                };
                if (fortifiedTarget != 0)
                {
                    var mask = id == Stat.AttackAndCastSpeedPlusPctWhileYouHaveFortify ? Wearer.MaximumFortification : Wearer.Fortified;
                    watched |= mask;
                    if ((wearer & mask) != 0)
                    {
                        Add(fortifiedTarget, value);
                        if (id == Stat.ArmourAndEvasionRatingPlusWhileFortified) Add(Stat.BaseEvasionRating, value);
                    }
                    continue;
                }
                if (id == Stat.BlockChanceOnDamageTakenPct)
                    (keys ??= []).Add(StatConditions.TakenDamage);
                else if (id == SavageHitAttackSpeed)
                    (keys ??= []).Add(StatConditions.TakenSavageHit);
                else if (TryKnownRecentEvent(name, out string key))
                {
                    (keys ??= []).Add(key);
                    var state = StatConditions.Of(name, subject);
                    if (!StatConditions.Counts(state)) continue;
                    int amount = StatConditions.Counted(name, value, state, subject, Stats.Has, out var targets);
                    if (targets is not null)
                    {
                        foreach (string target in targets)
                        {
                            uint stat = Stat.Of(target);
                            Add(stat == Stat.SkillAreaOfEffectPlusPct ? Stat.BaseSkillAreaOfEffectPlusPct : stat, amount);
                        }
                        continue;
                    }
                }
            }
            Add(id, value);
        }
        // Resolve phasing once across all sources, including overlapping kill and low-life windows.
        bool phaseOnLowLife = rolls.GetValueOrDefault(Stat.GainPhasingWhileYouHaveLowLife) > 0;
        if (recent is not null && (phaseOnLowLife || rolls.GetValueOrDefault(Stat.GainOnslaughtWhileOnLowLife) != 0))
            watched |= Wearer.LowLife;
        if (recent is not null && (phaseOnLowLife && (wearer & Wearer.LowLife) != 0
            || rolls.GetValueOrDefault(Stat.GainPhasingIfEnemyKilledRecently) > 0
                && recent.Contains(StatConditions.KilledEnemy)
            || rolls.GetValueOrDefault(Stat.PhasingIfBlockedRecently) > 0 && recent.Contains(StatConditions.Blocked)))
        {
            foreach (var (input, output) in global::Game.PhasingEquipment)
                if (rolls.GetValueOrDefault(input) is int amount and not 0) Add(output, amount);
        }
        if (watched != Wearer.None) ApplyFlaggedItemStats(stats, current);
        return keys is null ? [] : [.. keys];
    }

    static Presence RequiredPresence(IEnumerable<Item> items)
    {
        Presence required = Presence.None;
        foreach (var item in items)
            foreach (var mod in ItemModStats.AllMods(item))
                if (Program.Items.Mods.ByHash(mod.Hash) is { } row)
                    for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                        if (mod.Values[i] != 0)
                            required |= row.Stats[i].Id switch
                            {
                                Stat.LocalInfluenceModRequiresUniqueMonsterPresence => Presence.Unique,
                                Stat.LocalInfluenceModRequiresCelestialBossPresence => Presence.Pinnacle,
                                _ => Presence.None,
                            };
        return required;
    }

    /// <summary>Resolved live stats for a mercenary (for both server combat and client <c>0x1b3</c> Defence/Loadout sync).</summary>
    public sealed record ComputedStats(
        MonsterModSet Mods,
        IReadOnlyDictionary<uint, int> StatValues,
        uint MaxLife,
        uint MaxEnergyShield,
        int EquippedUniqueCount,
        IReadOnlyList<(uint Key, int Value)> ClientStats)
    {
        internal bool StartsWithEmptyShield => Mods.Effects[Stat.StartAtZeroEnergyShield] != 0
            || Mods.Effects[Stat.NoEnergyShieldRecovery] != 0;
        internal Wearer WatchedWearer { get; init; }
        internal Wearer AppliedWearer { get; init; }
        internal string[] WatchedEvents { get; init; } = [];
        internal IReadOnlySet<string> AppliedEvents { get; init; } = NoEvents;
        internal bool EventsChanged(RecentEvents events, double now)
        {
            foreach (string key in WatchedEvents)
                if (events.Happened(key, now) != AppliedEvents.Contains(key)) return true;
            return false;
        }
        internal Presence Watched { get; init; }
        internal Presence Applied { get; init; }
        internal (int Endurance, int Frenzy, int Power)? ChargeSnapshot { get; init; }
        public EquippedWeapons Weapons { get; init; } = EquippedWeapons.None;
        public bool HasActionSpeedFloorAura { get; init; }
        public bool HasPerquilsToeAura { get; init; }
        public (int Fortify, bool Culling, int CritMulti, int Iir, int Radius) KingmakerAura { get; init; }
        public (ushort Buff, uint Stat, int Value)[] HelmetEnemyAuras { get; init; } = [];
        public bool HasGarbNoCritAura { get; init; }
        public int SquirmingTerrorWorms { get; init; }
        public uint MaxWard { get; init; }
        public WornGrantedSkills.Grant? Feast { get; init; }
        public int MaxMana { get; init; }
        public WornGrantedSkills.Grant? Consecrate { get; init; }
        public PlayerMinions.Aura[] EquipmentAuras { get; init; } = [];
        public int TyrantResistance { get; init; }
        public int EyeResistance { get; init; }
        public int UncappedFireResistance { get; init; }
        public int MaxFireResistance { get; init; }
        public uint[] AvatarHosts { get; init; } = [];
    }

    static readonly HashSet<string> TwoHandClasses = new(
        ["Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Staff", "Warstaff", "Bow", "FishingRod"],
        StringComparer.OrdinalIgnoreCase);

    // [ESTIMATE] The wiki (Mercenary, 2026-11) says gear is "always at least magic rarity, typically moderately to
    // well-crafted", sometimes unique (Mercenary-exclusive uniques among them), and an Infamous Mercenary's is better rolled
    // with at least one unique. Retail's chances are server-side; these are this server's.
    // They are loot_constants rows (mercenary.gear.*); these literals are the fallbacks.
    const int UniqueChancePct = 3, MagicChancePct = 20, ExclusiveUniqueWeight = 10;
    // Lash of Retribution is the catalogue name of the belt that the client shows as Binds of Bloody Vengeance.
    static readonly HashSet<string> ExclusiveUniques = new(StringComparer.Ordinal)
        { "Azadi Crest", "Lash of Retribution", "The Ghastly Theatre", "Hand of Heresy", "Howlcrack", "Scornflux" };

    public static List<Worn> Roll(MercenaryTables.Class kind, MercenaryTables.Build build, int level, Random rng,
        bool allUnique, UniqueCatalog uniques, int uniqueChancePlusPct = 0)
    {
        int uniqueChancePct = (int)LootConstants.Get("mercenary.gear.unique_chance_pct", UniqueChancePct);
        int magicChancePct = (int)LootConstants.Get("mercenary.gear.magic_chance_pct", MagicChancePct);
        int exclusiveWeight = (int)LootConstants.Get("mercenary.gear.exclusive_unique_weight", ExclusiveUniqueWeight);
        var result = new List<Worn>();
        var looks = MercenaryGear.Of(kind, build, level, rng);
        ushort? arrow = Program.Items.Visual("DefaultArrow");
        var entries = new List<(VisibleItem Look, int Row, ItemCatalog.BaseType[] Pool)>(looks.Count);
        foreach (var look in looks)
        {
            if (look.Slot == MercenaryGear.MainHand && look.VisualIdentity == arrow) continue;
            // A bow and its quiver carry BowSetup.NoWeaponType, not a class row + 1: their class comes from the art.
            int row = look.Type is > 0 and < 255 and not BowSetup.NoWeaponType ? look.Type - 1
                : Program.Items.All.FirstOrDefault(t => t.VisualIdentity == look.VisualIdentity)?.ClassRow ?? -1;
            // The general drop table's bases only: no Heist experimental, Kalandra mirror, event or league-only bases.
            var pool = Program.Items.All.Where(t => MercenaryGear.Wearable(t) && t.CanBeMirrored && t.ClassRow == row && t.DropLevel <= level
                && !t.Id.Contains("StormBlade", StringComparison.Ordinal)
                && (!t.Components.Contains("Armour") || kind.AttributeTagIds.Count == 0
                    || t.Tags.Any(tag => kind.AttributeTagIds.Contains(tag))))
                .OrderBy(t => t.Id, StringComparer.Ordinal).ToArray();
            // Retail: a Mercenary only ever has Armour of its own Attributes, so a slot with no such base stays empty.
            if (pool.Length == 0) continue;
            entries.Add((look, row, pool));
        }

        List<UniqueCatalog.Definition> UniqueCandidates(ItemCatalog.BaseType[] pool, int row) =>
            uniques.All.Where(d => (!d.EncounterOnly || ExclusiveUniques.Contains(d.Name)) && !d.Corrupted && !d.Mirrored
                && !MercenaryTables.IsDisabledUnique(d.Name)
                && Program.Items.Find(d.BaseTypeId) is { } t && (pool.Any(p => p.Row == t.Row)
                    // A Mercenary-exclusive unique may be on a base outside the general drops (Hand of Heresy's Martyr Gloves,
                    // Lash of Retribution's Vanguard Belt). Only Armour has Attributes to match.
                    || ExclusiveUniques.Contains(d.Name) && t.ClassRow == row && t.DropLevel <= level
                        && (!t.Components.Contains("Armour") || kind.AttributeTagIds.Count == 0
                            || t.Tags.Any(tag => kind.AttributeTagIds.Contains(tag)))))
            .OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

        // An Infamous Mercenary wears at least one unique: choose from non-Body slots that have eligible uniques at this
        // level so an empty slot pool never silently leaves an Infamous Mercenary with zero uniques.
        byte? forcedUnique = null;
        if (build.Infamous && !allUnique)
        {
            var eligible = entries.Where(e => e.Look.Slot != MercenaryGear.Body && UniqueCandidates(e.Pool, e.Row).Count > 0)
                .Select(e => e.Look.Slot).ToArray();
            if (eligible.Length > 0) forcedUnique = eligible[rng.Next(eligible.Length)];
        }
        bool needInfamousUnique = build.Infamous && !allUnique;
        bool rolledUnique = false;
        foreach (var (look, row, pool) in entries)
        {
            Item? item = null;
            bool forceThis = look.Slot == forcedUnique || (needInfamousUnique && !rolledUnique && forcedUnique is null && look.Slot != MercenaryGear.Body);
            bool wantUnique = allUnique || forceThis
                || look.Slot != MercenaryGear.Body && rng.Next(10000) < (long)uniqueChancePct * Math.Max(0L, 100L + uniqueChancePlusPct);
            if (wantUnique)
            {
                var candidates = UniqueCandidates(pool, row);
                while (candidates.Count > 0 && item is null)
                {
                    // The Mercenary-exclusive uniques drop only from Mercenaries, so they are weighted up among the rest.
                    int roll = rng.Next(candidates.Sum(d => ExclusiveUniques.Contains(d.Name) ? exclusiveWeight : 1));
                    int pick = candidates.FindIndex(d => (roll -= ExclusiveUniques.Contains(d.Name) ? exclusiveWeight : 1) < 0);
                    item = uniques.Create(candidates[pick], rng);
                    candidates.RemoveAt(pick);
                    // Retail: the Mercenary must be within 70% of the item's level requirement, as in CanEquip.
                    if (item is not null && LevelRequirementOf(item) * 70 / 100 > level) item = null;
                }
                if (item is not null) rolledUnique = true;
                else if (look.Slot == forcedUnique) forcedUnique = null;
                if (item is null && allUnique) throw new InvalidOperationException($"No mercenary unique for equipment class {row}");
            }
            item ??= Program.Rolls.Roll(ItemCatalog.Create(pool[rng.Next(pool.Length)]) with { ItemLevel = (byte)level },
                !build.Infamous && rng.Next(100) < magicChancePct ? ItemRarity.Magic : ItemRarity.Rare, rng);
            // The build's own armour art stays on its armour slots whatever piece it wears (MercenaryGear.ArmourOf).
            var wornLook = MercenaryGear.IsArmourSlot(look.Slot) ? look : look with { VisualIdentity = item.VisualIdentity };
            result.Add(new(look.Slot, item with { ItemLevel = (byte)level }, wornLook));
        }
        return result;
    }

    /// <summary>Each Infamous Mercenary's own Infamous modifiers (Mods domain 41, item level 68), by its build name without
    /// "Infamous ". The data gives each modifier only its item slot (its spawn tag); which Mercenary wears it is the wiki's
    /// "Infamous modifiers by mercenary class" table. A name missing here (Cardinal, Warpriest of the Ruckus) has none.</summary>
    static readonly Dictionary<string, string[]> InfamousModifiers = new(StringComparer.Ordinal)
    {
        ["Ripper"] = ["MercenaryModRageDecaySpeed"], ["Eruptor"] = ["MercenaryModAshWarcries"],
        ["Earthshaker"] = ["MercenaryModAddCritPerExert"], ["Striker"] = ["MercenaryModDebilitate"],
        ["Bastion"] = ["MercenaryModFortificationDamageAura"], ["Swiftblade"] = ["MercenaryModUnaffectedShock"],
        ["Bloodletter"] = ["MercenaryModLifeCostOnLowLife"], ["Combatant"] = ["MercenaryModProjSpeedVariance"],
        ["Manyshot"] = ["MercenaryModClonesInheritGloves"], ["Toxicologist"] = ["MercenaryModSingleProjAOE"],
        ["Sniper"] = ["MercenaryModImpaleEffectFromDistance"], ["Flamequiver"] = ["MercenaryModLGOHIgnitedEnemies"],
        ["Blade Ambusher"] = ["MercenaryModTrapMineChain"], ["Bladecaster"] = ["MercenaryModMaxBlades"],
        ["Bladebitter"] = ["MercenaryModMaimDOT"], ["Shock Ambusher"] = ["MercenaryModMineLifeReserve"],
        ["Frosthand"] = ["MercenaryModCurseChillingAreas"], ["Withertouch"] = ["MercenaryModCurseEffect"],
        ["Reanimator"] = ["MercenaryModMinionFireConvertToChaos"], ["Stormhand"] = ["MercenaryModLightningSkillManaCostWhileShocked"],
        ["Cruel Mistress"] = ["MercenaryModSkipSacrifice"], ["Storming Zealot"] = ["MercenaryModConsecratedChaosRes"],
        ["Fallen Reverend"] = ["MercenaryModRecentMinionCrit", "MercenaryModRecoupWhileFrozen"],
        ["Warpriest"] = ["MercenaryModMinionCDR"], ["Kineticist"] = ["MercenaryModSpellslingerReservation"],
        ["Sanguimancer"] = ["MercenaryModTravelSkillCrit"], ["Mysterious Diver"] = ["MercenaryModReverseChillEffectChilledGround"],
    };

    /// <summary>[ESTIMATE] The wiki says an Infamous Mercenary "almost always" has an item with its Infamous modifier.</summary>
    const int InfamousModifierChancePct = 90;

    /// <summary>Adds an Infamous Mercenary's Infamous modifier, from item level 68, to the non-unique item it wears in that
    /// modifier's slot; equipment is returned as it is otherwise.</summary>
    public static List<Worn> WithInfamousModifier(List<Worn> equipment, MercenaryTables.Build build, int level, Random rng)
    {
        if (!build.Infamous || level < 68 || rng.Next(100) >= InfamousModifierChancePct
            || !InfamousModifiers.TryGetValue(build.Name.StartsWith("Infamous ", StringComparison.Ordinal) ? build.Name[9..] : build.Name,
                out var ids)) return equipment;
        var mod = Program.Items.Mods.ById(ids[rng.Next(ids.Length)]);
        if (mod is null || mod.SpawnWeights.FirstOrDefault(w => w.Weight > 0).Tag is not { } slotTag) return equipment;
        int at = equipment.FindIndex(w => w.Item.Rarity != ItemRarity.Unique
            && Program.Items.ByHash(w.Item.TypeHash)?.Tags.Contains(slotTag) == true);
        if (at < 0) return equipment;
        var values = mod.Stats.Select((_, i) => mod.RangeAt(i)).Select(r => rng.Next(r.Min, r.Max + 1)).ToArray();
        var worn = equipment[at];
        int cap = worn.Item.Rarity switch { ItemRarity.Rare => 3, ItemRarity.Magic => 1, _ => int.MaxValue };
        var added = new ItemMod(ModSection.Explicit, mod.Hash, values);
        var mods = new List<ItemMod>(worn.Item.Mods);
        if (mod.GenerationType is 1 or 2)
        {
            List<int> sameGen = [];
            for (int i = 0; i < mods.Count; i++)
            {
                if (mods[i].Section == ModSection.Explicit
                    && Program.Items.Mods.ByHash(mods[i].Hash) is { } existing
                    && existing.GenerationType == mod.GenerationType)
                    sameGen.Add(i);
            }
            if (sameGen.Count >= cap) mods[sameGen[rng.Next(sameGen.Count)]] = added;
            else mods.Add(added);
        }
        else mods.Add(added);
        equipment[at] = worn with { Item = worn.Item with { Mods = mods } };
        return equipment;
    }

    public static IReadOnlyList<VisibleItem> Looks(IReadOnlyList<Worn> equipment, IReadOnlyList<VisibleItem> fallback) =>
        [.. fallback.Select(l => equipment.FirstOrDefault(e => e.Slot == l.Slot)?.Look ?? l)];

    /// <summary>Maps a <see cref="MercenaryGear"/> visual slot to its <see cref="PlayerInventories"/> equipment row (1..10).</summary>
    public static byte? EquipmentRowOfVisualSlot(byte visualSlot, string? itemClass) => visualSlot switch
    {
        MercenaryGear.Body => PlayerInventories.BodyArmour,
        MercenaryGear.MainHand => PlayerInventories.Weapon1,
        MercenaryGear.OffHand => string.Equals(itemClass, "Bow", StringComparison.OrdinalIgnoreCase)
            ? PlayerInventories.Weapon1 : PlayerInventories.Offhand1,
        MercenaryGear.Back => PlayerInventories.Offhand1, // Quiver sits in Offhand1 slot
        MercenaryGear.Helmet => PlayerInventories.Helmet,
        MercenaryGear.Amulet => PlayerInventories.Amulet,
        MercenaryGear.Ring1 => PlayerInventories.Ring1,
        MercenaryGear.Ring2 => PlayerInventories.Ring2,
        MercenaryGear.Gloves => PlayerInventories.Gloves,
        MercenaryGear.Boots => PlayerInventories.Boots,
        MercenaryGear.Belt => PlayerInventories.Belt,
        _ => null,
    };

    /// <summary>Converts rolled <see cref="Worn"/> equipment into positioned <see cref="InventoryItem"/> entries at exact
    /// <c>MercenaryInventories</c> cell-X coordinates (<c>Y = 0</c>) for manager-1 encounter inventories or <c>Mercenary1..3</c>.</summary>
    public static List<InventoryItem> ToInventoryItems(IReadOnlyList<Worn> equipment, uint startingId = 1)
    {
        List<InventoryItem> items = [];
        HashSet<byte> occupiedRows = [];
        uint nextId = startingId;
        foreach (var worn in equipment)
        {
            string? cls = Program.Items.ByHash(worn.Item.TypeHash)?.Class;
            if (EquipmentRowOfVisualSlot(worn.Slot, cls) is not byte equipRow) continue;
            if (!occupiedRows.Add(equipRow)) continue;
            if (PlayerInventories.MercenarySlotForEquipmentRow(equipRow) is not { } spec) continue;
            items.Add(new InventoryItem(nextId++, spec.CellX, 0, worn.Item with { Identified = true }));
        }
        return items;
    }

    /// <summary>Builds <see cref="VisibleItem"/> entries for a mercenary entity's <c>Inventories</c> component from its
    /// equipped <c>Mercenary1..3</c>/<c>MercenaryTemporary</c> inventory items. The build's own armour art
    /// (<see cref="MercenaryGear.ArmourOf"/>) keeps its slots whatever is equipped there; the weapons, quiver and jewellery
    /// show the items.</summary>
    public static IReadOnlyList<VisibleItem> VisualsFromItems(MercenaryTables.Class kind, MercenaryTables.Build build,
        IReadOnlyList<InventoryItem> items)
    {
        var looks = new Dictionary<byte, VisibleItem>();
        // The build's armour art first: it is the class's look, so an equipped armour piece does not replace it.
        foreach (var def in MercenaryGear.ArmourOf(build))
            looks[def.Slot] = def;

        ushort? arrow = Program.Items.Visual("DefaultArrow");
        foreach (var invItem in items)
        {
            if (PlayerInventories.MercenarySlotAtX(invItem.X) is not { } spec) continue;
            var baseType = Program.Items.ByHash(invItem.Item.TypeHash);
            if (baseType is null) continue;
            ushort vis = invItem.Item.VisualIdentity != 0 ? invItem.Item.VisualIdentity : baseType.VisualIdentity;
            byte type = baseType.ClassRow is >= 0 and < 255 ? (byte)(baseType.ClassRow + 1) : (byte)1;

            switch (spec.EquipmentRow)
            {
                case PlayerInventories.Weapon1:
                    if (string.Equals(baseType.Class, "Bow", StringComparison.OrdinalIgnoreCase))
                    {
                        if (arrow is ushort arrowVis)
                            looks[MercenaryGear.MainHand] = new(MercenaryGear.MainHand, arrowVis, baseType.Stance, type);
                        looks[MercenaryGear.OffHand] = new(MercenaryGear.OffHand, vis, BowSetup.NoStance, BowSetup.NoWeaponType);
                    }
                    else
                    {
                        looks[MercenaryGear.MainHand] = new(MercenaryGear.MainHand, vis, baseType.Stance, type);
                    }
                    break;
                case PlayerInventories.Offhand1:
                    if (string.Equals(baseType.Class, "Quiver", StringComparison.OrdinalIgnoreCase))
                        looks[MercenaryGear.Back] = new(MercenaryGear.Back, vis, BowSetup.NoStance, BowSetup.NoWeaponType);
                    else
                        looks[MercenaryGear.OffHand] = new(MercenaryGear.OffHand, vis, baseType.Stance, type);
                    break;
                case PlayerInventories.BodyArmour:
                    looks.TryAdd(MercenaryGear.Body, new(MercenaryGear.Body, vis, BowSetup.NoStance, type));
                    break;
                case PlayerInventories.Helmet:
                    looks.TryAdd(MercenaryGear.Helmet, new(MercenaryGear.Helmet, vis, BowSetup.NoStance, type));
                    break;
                case PlayerInventories.Gloves:
                    looks.TryAdd(MercenaryGear.Gloves, new(MercenaryGear.Gloves, vis, BowSetup.NoStance, type));
                    break;
                case PlayerInventories.Boots:
                    looks.TryAdd(MercenaryGear.Boots, new(MercenaryGear.Boots, vis, BowSetup.NoStance, type));
                    break;
                case PlayerInventories.Ring1:
                    looks[MercenaryGear.Ring1] = new(MercenaryGear.Ring1, vis, BowSetup.NoStance, type);
                    break;
                case PlayerInventories.Ring2:
                    looks[MercenaryGear.Ring2] = new(MercenaryGear.Ring2, vis, BowSetup.NoStance, type);
                    break;
                case PlayerInventories.Belt:
                    looks[MercenaryGear.Belt] = new(MercenaryGear.Belt, vis, BowSetup.NoStance, type);
                    break;
                case PlayerInventories.Amulet:
                    looks[MercenaryGear.Amulet] = new(MercenaryGear.Amulet, vis, BowSetup.NoStance, type);
                    break;
            }
        }
        return [.. looks.Values.OrderBy(v => v.Slot)];
    }

    /// <summary>Exact server-side mirror of client <c>CanMercenaryEquipItem</c> (<c>0x142480d70</c>), plus extensible
    /// <see cref="GameEvents.CompanionRules"/> / <see cref="GameEvents.CompanionEquip"/> hooks for mods.
    /// Returns <c>null</c> when allowed, or a descriptive refusal string when rejected.</summary>
    public static string? CanEquip(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, bool isPermanent, byte equipmentRow, Item item, IReadOnlyList<InventoryItem>? currentItems = null)
    {
        if (!isPermanent) return "temporary mercenary gear is locked";
        if (Program.Items.ByHash(item.TypeHash) is not { } baseType) return "unknown item type";

        // 1. Identified check (0x142480de1)
        if (!item.Identified) return "mercenary cannot equip unidentified item";

        // Check Phase 2 / mod hooks
        var playerStats = PlayerStatValues(player);
        var rules = GameEvents.ResolveCompanionRules(player, playerStats.GetValueOrDefault(Stat.CanHaveActiveMercenaryFollower) > 0);
        var equipCheck = GameEvents.ResolveCompanionEquip(player, equipmentRow, item, mercLevel, isPermanent);
        if (equipCheck.Refusal is not null) return equipCheck.Refusal;
        bool waiveUniqueSlots = rules.AllowAllUniqueSlots || equipCheck.AllowUnique;

        // 2. Unique checks (0x142480df3..0x142481026)
        if (item.Rarity == ItemRarity.Unique)
        {
            string? uniqueName = item.CustomName ?? UniqueNameOf(item);
            if (MercenaryTables.IsDisabledUnique(uniqueName))
                return "mercenary cannot equip disabled unique item";

            if (!waiveUniqueSlots)
            {
                if (equipmentRow == PlayerInventories.BodyArmour)
                    return "mercenary cannot equip unique body armour";
                uint? reqStat = equipmentRow switch
                {
                    PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3 => Stat.MercenaryCanUseUniqueRing,
                    PlayerInventories.Amulet => Stat.MercenaryCanUseUniqueAmulet,
                    PlayerInventories.Belt => Stat.MercenaryCanUseUniqueBelt,
                    PlayerInventories.Helmet => Stat.MercenaryCanUseUniqueHelmet,
                    PlayerInventories.Boots => Stat.MercenaryCanUseUniqueBoots,
                    PlayerInventories.Gloves => Stat.MercenaryCanUseUniqueGloves,
                    PlayerInventories.Weapon1 or PlayerInventories.Offhand1 => Stat.MercenaryCanUseUniqueWeaponsShieldsAndQuivers,
                    _ => null,
                };
                if (reqStat is uint stat && playerStats.GetValueOrDefault(stat) <= 0)
                    return "mercenary cannot equip that type of unique item";
            }
        }

        // 3. Level requirement check (0x142480f9b): floor(reqLevel * 70 / 100) <= mercLevel
        int effectiveReq = LevelRequirementOf(item) * 70 / 100;
        if (effectiveReq > mercLevel)
            return $"mercenary level {mercLevel} is too low (needs {effectiveReq})";

        // 4. Armour attribute tag check (0x142481078..0x1424811e7)
        if (baseType.Components.Contains("Armour") && kind.AttributeTagIds.Count > 0)
        {
            bool tagMatch = baseType.Tags.Any(t => kind.AttributeTagIds.Contains(t));
            if (!tagMatch)
                return $"mercenary ({kind.Attribute}) cannot wear that armour type";
        }

        // 5. Weapon / Offhand wieldable class, offhand mode, and 2H cross-slot check (0x1424811e7..0x142481260)
        if (equipmentRow is PlayerInventories.Weapon1 or PlayerInventories.Offhand1)
        {
            if (build.WieldableItemClasses.Length > 0 && !build.WieldableItemClasses.Contains(baseType.ClassRow))
                return $"mercenary build {build.Name} cannot wield {baseType.Class}";

            if (equipmentRow == PlayerInventories.Offhand1)
            {
                if (build.OffhandMode == 0)
                    return $"mercenary build {build.Name} cannot use an offhand item";
                if (build.OffhandMode == 3
                    && baseType.ClassRow != MercenaryTables.ShieldClassRow
                    && baseType.ClassRow != MercenaryTables.QuiverClassRow)
                    return $"mercenary build {build.Name} can only use a shield or quiver in the offhand";
            }

            if (currentItems is not null)
            {
                if (equipmentRow == PlayerInventories.Offhand1
                    && PlayerInventories.MercenarySlotForEquipmentRow(PlayerInventories.Weapon1) is { } mainSpec
                    && currentItems.FirstOrDefault(i => i.X == mainSpec.CellX) is { } mainItem
                    && Program.Items.ByHash(mainItem.Item.TypeHash) is { } mainBt)
                {
                    bool mainIsBow = string.Equals(mainBt.Class, "Bow", StringComparison.OrdinalIgnoreCase);
                    bool offIsQuiver = baseType.ClassRow == MercenaryTables.QuiverClassRow;
                    if (mainIsBow && !offIsQuiver)
                        return "only a quiver can be equipped with a bow";
                    if (!mainIsBow && TwoHandClasses.Contains(mainBt.Class))
                        return "cannot equip offhand with a two-handed weapon";
                }
                else if (equipmentRow == PlayerInventories.Weapon1
                    && TwoHandClasses.Contains(baseType.Class)
                    && PlayerInventories.MercenarySlotForEquipmentRow(PlayerInventories.Offhand1) is { } offSpec
                    && currentItems.FirstOrDefault(i => i.X == offSpec.CellX) is { } offItem
                    && Program.Items.ByHash(offItem.Item.TypeHash) is { } offBt)
                {
                    bool newIsBow = string.Equals(baseType.Class, "Bow", StringComparison.OrdinalIgnoreCase);
                    bool offIsQuiver = offBt.ClassRow == MercenaryTables.QuiverClassRow;
                    if (!newIsBow || !offIsQuiver)
                        return "unequip offhand before equipping a two-handed weapon";
                }
            }
        }

        // 6. Abyssal socket count check (0x142481261..0x1424812da)
        if (item.Sockets.Count > 0)
        {
            int abyssCount = item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
            if (abyssCount > 0)
            {
                var localStats = ItemModStats.Sum([item], Program.Items.Mods, local: true);
                int maxAbyss = localStats.GetValueOrDefault(Stat.LocalHasXAbyssSockets);
                if (abyssCount > maxAbyss)
                    return "mercenary cannot equip item with excess abyssal sockets";
            }
        }

        return null;
    }

    static int LevelRequirementOf(Item item) => Math.Max(0, Item.LevelRequirementOf?.Invoke(item) ?? item.RequiredLevel
        ?? Program.Items.ByHash(item.TypeHash)?.DropLevel ?? 0);

    static string? UniqueNameOf(Item item) =>
        item.NameWords.Count > 0 ? MercenaryTables.WordTextOf(item.NameWords[0]) : null;

    /// <summary>The map instance's frozen area stats (the map owner's Atlas, map mods and scarabs) when opened through the
    /// Map Device, falling back to <see cref="AreaLeagueStats"/> for dev <c>/goto</c> maps and tests.</summary>
    public static IReadOnlyDictionary<uint, int> MapStatsOf(Player player) =>
        player.Instance is { Map: not null, KeptAreaStats: { } kept } ? kept : AreaLeagueStats(player);

    // Faith in Arms uses a stable roll per encounter actor. The camp, duel and temporary
    // hire share slot 0. Wilds keep their own slot in the saved run even when an escort changes bodies.
    internal static MonsterModSet EncounterShrine(Player player, IReadOnlyDictionary<uint, int> area, int slot, MonsterModSet mods)
    {
        if (mods.ShrineBuffRows is not null || area.GetValueOrDefault(Stat.MapMercenaryHasRandomShrineEffect) <= 0
            || !MapDevices.IsMapArea(player.Layout.Hash))
            return mods;
        int seed = unchecked(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ 0x53485249 ^ slot * 7919);
        return RollMonsterShrineBuffs(mods, 1, new Random(seed));
    }

    public static MonsterModSet Effects(IReadOnlyList<Worn> equipment, int difficulty = 0, IReadOnlyDictionary<uint, int>? area = null) =>
        Effects(equipment, difficulty, area, equipment.Count == 0 ? (byte)1 : equipment[0].Item.ItemLevel);

    public static MonsterModSet Effects(IReadOnlyList<Worn> equipment, int difficulty, IReadOnlyDictionary<uint, int>? area, byte level)
    {
        // Wild mercenaries use the same equipped slots as escorts, without the duel's encounter scaling.
        var stats = new Dictionary<uint, int>();
        var loadout = ApplyEquipmentMods(stats, ToInventoryItems(equipment), Presence.None, duel: true);
        AddEncounterDefences(stats, loadout.Equipment, shieldMorePct: 0);
        ApplyEquippedAttributes(stats, level, loadout.Conditions, loadout.Hands);
        stats[Stat.MonsterNoAdditionalPlayerScaling] = 1;
        stats[Stat.MaximumLifePlusPct] = stats.GetValueOrDefault(Stat.MaximumLifePlusPct) + difficulty;
        stats[Stat.DamagePlusPct] = stats.GetValueOrDefault(Stat.DamagePlusPct) + difficulty;
        if (area is not null) AddMapMercenaryStats(stats, area, foundInMap: true, allied: false);
        MonsterModEffects.FoldArmourAndEvasion(stats);
        return new([], [], new MonsterModEffects(stats));
    }

    /// <summary>Hostile duel combat modifiers for an encounter or escort Mercenary: combines retail
    /// <c>MercenaryBuildExtraStats</c>, worn gear affixes and local Armour/Evasion/ES/Block, innate attribute bonuses,
    /// <c>Mercenary.ot</c>'s unique damage/speed cancellation (<c>-70%</c> / <c>-33%</c> so <c>MonsterUnique5/8</c> do
    /// not double-multiply <c>ExtraStats.damage_+% </c>), baseline unique resistances (since <c>Mercenary*</c> varieties
    /// have <c>Resistances = None</c>), and encounter life/ES scaling to compensate for <c>LifeMultiplier = 22..46</c>.</summary>
    public static MonsterModSet DuelEffects(MercenaryTables.Build build, byte level, byte areaLevel,
        IReadOnlyList<Worn> equipment, int difficulty = 0, IReadOnlyDictionary<uint, int>? area = null)
    {
        const int DuelEncounterLifeMorePct = 300; // 4x on top of LifeMultiplier (22..46) * Unique2 (7.98x) * ExtraStats
        const int DuelBaseEleResPct = 30;
        const int DuelBaseChaosResPct = 15;

        var stats = MercenaryTables.EvaluateExtraStats(build, level, areaLevel);
        var loadout = ApplyEquipmentMods(stats, ToInventoryItems(equipment), Presence.None, duel: true);

        AddEncounterDefences(stats, loadout.Equipment, DuelEncounterLifeMorePct);
        ApplyEquippedAttributes(stats, level, loadout.Conditions, loadout.Hands);

        // Metadata/Monsters/Mercenaries/Mercenary.ot innate modifiers cancelling MonsterUnique5 (+70%) and MonsterUnique8 (+33%/-33%),
        // plus monster_no_additional_player_scaling = 1 so party member count does not inflate mercenary life.
        stats[Stat.MonsterNoAdditionalPlayerScaling] = 1;
        stats[Stat.MonsterRarityDamagePlusPctFinal] = stats.GetValueOrDefault(Stat.MonsterRarityDamagePlusPctFinal) - 70;
        stats[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] =
            stats.GetValueOrDefault(Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal) - 33;

        // Baseline unique-duel resistances (Mercenary* varieties have Resistances = None) and encounter boss-tier life scaling.
        stats[Stat.BaseResistAllElementsPct] = stats.GetValueOrDefault(Stat.BaseResistAllElementsPct) + DuelBaseEleResPct;
        stats[Stat.BaseChaosDamageResistancePct] = stats.GetValueOrDefault(Stat.BaseChaosDamageResistancePct) + DuelBaseChaosResPct;
        stats[MonsterModCatalog.EncounterLifeStat] = stats.GetValueOrDefault(MonsterModCatalog.EncounterLifeStat) + DuelEncounterLifeMorePct;

        stats[Stat.MaximumLifePlusPct] = stats.GetValueOrDefault(Stat.MaximumLifePlusPct) + difficulty;
        stats[Stat.DamagePlusPct] = stats.GetValueOrDefault(Stat.DamagePlusPct) + difficulty;
        if (area is not null) AddMapMercenaryStats(stats, area, foundInMap: true, allied: false);
        MonsterModEffects.FoldArmourAndEvasion(stats);
        return new([], [], new MonsterModEffects(stats));
    }

    static void AddEncounterDefences(Dictionary<uint, int> stats, (byte Row, InventoryItem Item)[] equipment, int shieldMorePct)
    {
        int gearArmour = 0, gearEvasion = 0, gearEs = 0, gearBlock = 0;
        foreach (var (row, slot) in equipment)
        {
            var item = slot.Item;
            if (Program.Items.ByHash(item.TypeHash) is not { } bt || !bt.Components.Contains("Armour")) continue;
            var (itemArm, itemEva, itemEs, itemBlock) = ArmourDefences(item, bt);
            gearArmour += itemArm;
            gearEvasion += itemEva;
            gearEs += itemEs;
            gearBlock += itemBlock;
            if (row == PlayerInventories.Offhand1 && bt.ClassRow == MercenaryTables.ShieldClassRow)
                AddShieldConversions(stats, itemArm, itemEva, itemEs);
        }
        if (gearArmour > 0) stats[Stat.BasePhysicalDamageReductionRating] = stats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + gearArmour;
        if (gearEvasion > 0) stats[Stat.BaseEvasionRating] = stats.GetValueOrDefault(Stat.BaseEvasionRating) + gearEvasion;
        if (gearEs > 0)
            stats[Stat.BaseMaximumEnergyShield] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.BaseMaximumEnergyShield) + (long)gearEs * (100 + shieldMorePct) / 100);
        if (gearBlock > 0) stats[Stat.MonsterBaseBlockPct] = stats.GetValueOrDefault(Stat.MonsterBaseBlockPct) + gearBlock;
    }

    static void AddLocalStat(Dictionary<uint, int> stats, Item item, uint key)
    {
        int value = ItemModStats.LocalValue(item, Program.Items.Mods, key);
        if (value != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
    }

    // Both the encounter and the follower use the equipment rows of the items they actually wear.
    static ((byte Row, InventoryItem Item)[] Equipment, Item[] Equipped,
        ConditionalHandSlots Hands, IReadOnlyDictionary<string, bool> Flags, IReadOnlyDictionary<string, bool> Conditions,
        string[] WatchedEvents, Wearer WatchedWearer)
        ApplyEquipmentMods(Dictionary<uint, int> stats, IReadOnlyList<InventoryItem> items, Presence nearby, bool duel, IReadOnlySet<string>? recent = null,
            Wearer wearer = Wearer.None)
    {
        if (items.Any(item => PlayerInventories.MercenarySlotAtX(item.X)?.EquipmentRow == PlayerInventories.Helmet
            && ItemModStats.ModifierStatValue(item.Item, Program.Items.Mods, Stat.DisableChestSlot) != 0))
            items = [.. items.Where(item => PlayerInventories.MercenarySlotAtX(item.X)?.EquipmentRow != PlayerInventories.BodyArmour)];
        var equipment = items.Select(i => (PlayerInventories.MercenarySlotAtX(i.X)?.EquipmentRow ?? byte.MaxValue, i)).ToArray();
        if (Array.FindIndex(equipment, slot => slot.Item1 is PlayerInventories.Ring1 or PlayerInventories.Ring2
            && ItemModStats.LocalValue(slot.i.Item, Program.Items.Mods, Stat.LocalRingDisableOtherRing) != 0) is >= 0 and var exclusive)
            equipment = equipment.Where((slot, index) => index == exclusive
                || slot.Item1 is not (PlayerInventories.Ring1 or PlayerInventories.Ring2)).ToArray();
        var equipped = equipment.Select(slot => slot.i.Item).Concat(RingReflections(equipment, _ => true, Program.Items.Mods)).ToArray();
        var rings = ConditionalRings(equipment, mods: Program.Items.Mods);
        var hands = ConditionalHands(equipment, mods: Program.Items.Mods);
        var conditions = new Dictionary<string, bool>
        {
            ["_while_no_life_is_reserved"] = true,
            // Mercenaries cannot use flasks and never inherit their owner's flask state.
            ["_if_affected_by_no_flasks"] = true,
            ["_while_using_flask"] = false,
            ["_during_flask_effect"] = false,
            [StatConditions.DuringAnyFlaskEffect] = false,
            [StatConditions.UniqueEnemyInPresence] = (nearby & Presence.Unique) != 0,
            [StatConditions.CelestialBossInPresence] = (nearby & Presence.Pinnacle) != 0,
        };
        var counts = EquipmentConditionValues(equipment, Program.Items);
        var main = equipment.Where(e => e.Item1 == PlayerInventories.Weapon1).Select(e => e.i).ToArray();
        var off = equipment.Where(e => e.Item1 == PlayerInventories.Offhand1).Select(e => e.i).ToArray();
        var profile = WeaponProfileFrom(row => row == PlayerInventories.Weapon1 ? main : off,
            static _ => false, Program.Items, activeSet: true, static () => false);
        SetWeaponConditionFlags(conditions, profile);
        if (recent is not null)
        {
            conditions[RecentlyDamagedByHitItemFlag] = recent.Contains(StatConditions.TakenDamage);
            conditions[RecentSavageHitItemFlag] = recent.Contains(StatConditions.TakenSavageHit);
        }
        else
        {
            conditions["_while_fortified"] = false;
            conditions["_while_you_have_fortify"] = false;
            conditions[StatConditions.MaximumFortification] = false;
        }
        foreach (var (flag, value) in rings.Flags) conditions[flag] = value;
        var flags = QualifiedEquipmentItemFlags(conditions, equipment, Program.Items);
        // Socketed eyes contribute their own rolls, scaled by the host. Only the host occupies
        // an equipment slot for influence, unique item and corruption requirements.
        var sources = AbyssJewels.Sources(equipped, Program.Items).ToArray();
        var subject = new StatConditions.Subject(
            DualWield: profile.DualWield, Shield: profile.Shield, TwoHanded: profile.TwoHand,
            OneHanded: profile.OneHand, OffHandEmpty: off.Length == 0, Axe: profile.Axe,
            Value: key => counts.TryGetValue(key, out int value) ? value : null,
            ItemValue: (item, key) => rings.Value(item, key) ?? hands.Value(item, key), Flags: flags, NamedConditions: NamedItemConditionSuffixes,
            InfluencedEquipment: equipped,
            // The hired companion hit builder reads these stats directly.
            DeferFold: duel ? null : static name => name is "physical_damage_while_dual_wielding_+%" or "attack_speed_while_dual_wielding_+%"
                or "unique_ignite_chance_%_when_in_main_hand");
        var modStats = ItemModStats.Sum(sources, Program.Items.Mods, subject: subject, statExists: Stats.Has);
        var events = ApplyItemRolls(stats, modStats, subject, recent, wearer, out var watchedWearer);
        if (equipped.All(item => !item.Corrupted))
        {
            stats[Stat.MaximumLifePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.MaximumLifePlusPct)
                + stats.GetValueOrDefault(Stat.LifePlusPctWithNoCorruptedEquippedItems));
            stats[Stat.BaseLifeRegenerationRatePerMinute] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute)
                + stats.GetValueOrDefault(Stat.LifeRegenerationPerMinuteWithNoCorruptedEquippedItems));
        }
        if (sources.Length > equipped.Length) ApplyWornAbyssBonuses(sources, Program.Items, stats);
        const uint conflux = Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems;
        if (stats.ContainsKey(conflux)
            && counts["equipped_unique_influence_amoung_equipped_non_amulet"] < 6)
            stats.Remove(conflux);
        ItemStatAliases.Apply(stats);
        if (!duel)
        {
            ApplyFlaggedItemStats(stats, flags);
            ApplyRecentSavageHitItemStats(stats, Program.Stats, flags);
        }
        if (rings.Left is not null || rings.Right is not null)
            ApplyRingSlotStats(equipment, NoInactive, null, Program.Items, subject, stats);
        void Polaric(Item? ring, Item? opposite, uint key)
        {
            if (ring is null) return;
            var source = ReflectsOtherRing(ring, Program.Items.Mods) ? opposite : ring;
            if (source is null || ReflectsOtherRing(source, Program.Items.Mods)) return;
            AddLocalStat(stats, source, key);
        }
        Polaric(rings.Left, rings.Right, Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy);
        Polaric(rings.Right, rings.Left, Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy);
        ApplyItemLocalRows(equipment, NoInactive, Program.Items.Mods, stats);
        // Apply empty-socket pool bonuses (e.g. The Untouched Soul) from the mercenary's equipped items.
        EmptySocketPools.Apply(equipped, stats);
        // Per-item rules read only the sockets on the item that owns the roll.
        EmptySocketPools.ApplyItemSocketScaling(equipped, Program.Items.Mods, stats);
        EmptySocketPools.ApplySocketedRedGemRecoup(equipped, Program.Items, stats);
        EmptySocketPools.ApplySocketedImmortalAmbition(equipped, Program.Items, stats);
        return (equipment, equipped, hands, flags, conditions, events, watchedWearer);
    }

    static void ApplyMercenaryOnslaught(Dictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.CurrentlyHasOnslaught) != 0) return;
        ApplyMercenaryOnslaught(stats, stats.GetValueOrDefault(Stat.OnslaughtEffectPlusPct),
            stats.GetValueOrDefault(Stat.BaseAvoidChillPctWhileHaveOnslaught));
        ApplyOnslaughtEquipment(stats, key => stats.GetValueOrDefault(key));
    }

    // Equipment bonuses during Onslaught are separate from the scaled buff itself.
    internal static void ApplyOnslaughtEquipment(Dictionary<uint, int> stats, Func<uint, int> get)
    {
        void Add(uint key, long amount)
        {
            if (amount != 0) stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key) + amount);
        }
        int combined = get(Stat.AvoidFreezeChillIgnitePctWhileHaveOnslaught);
        // BaseAvoidChillPctWhileHaveOnslaught is already applied by ApplyMercenaryOnslaught.
        Add(Stat.BaseAvoidChillPct, (long)get(Stat.AvoidChillPctWhileHaveOnslaught) + combined);
        Add(Stat.BaseAvoidFreezePct, (long)get(Stat.BaseAvoidFreezePctWhileHaveOnslaught)
            + get(Stat.AvoidFreezePctWhileHaveOnslaught) + combined);
        Add(Stat.BaseAvoidIgnitePct, (long)get(Stat.BaseAvoidIgnitePctWhileHaveOnslaught)
            + get(Stat.AvoidIgnitePctWhileHaveOnslaught) + combined);
        Add(Stat.BaseAvoidShockPct, (long)get(Stat.BaseAvoidShockPctWhileHaveOnslaught)
            + get(Stat.AvoidShockPctWhileHaveOnslaught));
        int speed = get(Stat.AttackCastAndMovementSpeedPlusPctDuringOnslaught);
        Add(Stat.BaseMovementVelocityPlusPct, speed);
        Add(Stat.AttackAndCastSpeedPlusPct, (long)speed + get(Stat.AttackAndCastSpeedPlusPctDuringOnslaught));
        Add(Stat.AccuracyRatingPlusPct, get(Stat.AccuracyRatingPlusPctDuringOnslaught));
        Add(Stat.CombinedArmourAndEvasionRatingPlusPct, get(Stat.ArmourAndEvasionPlusPctDuringOnslaught));
        Add(Stat.PhysicalDamageReductionRatingPlusPct, get(Stat.ArmourPlusPctDuringOnslaught));
        Add(Stat.AttackDamagePlusPct, get(Stat.AttackDamagePlusPctWhileOnslaughtActive));
    }

    internal static void ApplyMercenaryOnslaught(Dictionary<uint, int> stats, int effectPct, int avoidChill)
    {
        stats[Stat.CurrentlyHasOnslaught] = 1;
        double effect = Math.Max(0, 1 + effectPct / 100.0);
        int bonus = UtilityFlasks.Scale(20, effect);
        if (bonus != 0)
        {
            stats[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackSpeedPlusPct) + bonus);
            stats[Stat.BaseCastSpeedPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + bonus);
            stats[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + bonus);
        }
        if (avoidChill != 0)
            stats[Stat.BaseAvoidChillPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseAvoidChillPct) + avoidChill);
    }

    /// <summary>The map's stats on a Mercenary in a map. Faith in Arms, Trarthan Vapours and the Aura Effect / Cooldown
    /// Recovery small nodes ("Mercenaries found in your Maps") apply to encounter/wild Mercenaries and temporary Mercenaries
    /// hired in that map (<paramref name="foundInMap"/>), not permanent Luminary followers brought from the roster. Contract
    /// Killers ("Allied Mercenaries in your Maps") applies to all allied Mercenaries (<paramref name="allied"/>).</summary>
    public static void AddMapMercenaryStats(Dictionary<uint, int> stats, IReadOnlyDictionary<uint, int> area,
        bool foundInMap = true, bool allied = true)
    {
        void Add(uint key, int value)
        {
            if (value != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
        }
        if (foundInMap)
        {
            Add(Stat.AuraEffectPlusPct, area.GetValueOrDefault(Stat.MapMercenaryAuraEffectPlusPct));
            Add(Stat.BaseCooldownSpeedPlusPct, area.GetValueOrDefault(Stat.MapMercenaryCooldownSpeedPlusPct));
            // shortcut: Onslaught is applied as its BuffDefinitions row 215 stats (no buff icon on the Mercenary).
            if (area.GetValueOrDefault(Stat.MapMercenaryHaveOnslaught) > 0)
                ApplyMercenaryOnslaught(stats);
        }
        if (allied)
        {
            // Contract Killers: kept under its own key; the per-hit offence reads it against Mercenary and Rogue Exile targets.
            Add(Stat.MapAlliedMercenaryDamagePlusPctFinalVsMercenariesAndRogueExiles,
                area.GetValueOrDefault(Stat.MapAlliedMercenaryDamagePlusPctFinalVsMercenariesAndRogueExiles));
        }
    }

    /// <summary>Computes live server combat modifiers and client <c>0x1b3</c> Defence/Luminary stats for a hired mercenary.</summary>
    public static ComputedStats ComputeStats(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items, bool isPermanent,
        IReadOnlyList<MercenaryTables.RolledSkill>? skills = null, IReadOnlyDictionary<uint, int>? receivedAuras = null) =>
        ComputeStats(player, kind, build, mercLevel, areaLevel, items, isPermanent, skills, receivedAuras, esRecharging: false);

    static readonly HashSet<uint> NoInactive = [];

    public static ComputedStats ComputeStats(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items, bool isPermanent,
        IReadOnlyList<MercenaryTables.RolledSkill>? skills, IReadOnlyDictionary<uint, int>? receivedAuras, bool esRecharging) =>
        ComputeEquipped(player, kind, build, mercLevel, areaLevel, items, isPermanent, skills, receivedAuras, esRecharging, Presence.None);

    // Rebuild once from this companion's raw sources. The owner can have a different level,
    // different attributes and different keystones. Suppression only removes inherent grants.
    static void ApplyEquippedAttributes(Dictionary<uint, int> stats, byte level,
        IReadOnlyDictionary<string, bool> conditions, ConditionalHandSlots hands, LeagueRuntime? league = null)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        void Add(uint key, long value)
        {
            if (value != 0) stats[key] = ActorScale.Saturate((long)Get(key) + value);
        }

        if (Get(Stat.ModifiersToAttributesInsteadApplyToAscendance) != 0)
        {
            var raw = new Dictionary<uint, long>();
            foreach (var (key, value) in stats)
                if (AttributeModifiers.IsInput(key)) raw[key] = value;
            ConvertOmniscience(stats, raw, league);
        }

        var attributes = AttributeModifiers.From(Get);
        var (str, dex, intel) = attributes.Apply(Get(Stat.Strength), Get(Stat.Dexterity), Get(Stat.Intelligence));
        if (str > intel && Get(Stat.DexterityPlusPctIfStrengthHigherThanIntelligence) is int extraDex and not 0)
        {
            attributes = attributes with { DexterityPct = attributes.DexterityPct + extraDex };
            dex = attributes.Apply(dexterity: Get(Stat.Dexterity)).Dexterity;
        }
        stats[Stat.Strength] = str;
        stats[Stat.Dexterity] = dex;
        stats[Stat.Intelligence] = intel;

        bool noAllInherent = Get(Stat.KeystoneSupremeProdigy) != 0;
        bool magebane = Get(Stat.KeystoneMagebane) != 0;
        if (!noAllInherent && Get(InherentAttributeBonuses.NoStrengthBonuses) == 0)
        {
            if (Get(InherentAttributeBonuses.NoLifeFromStrength) == 0) Add(Stat.BaseMaximumLife, str / 2);
            double strDmg = DamageStats.StrengthDamageBonus(Get);
            if (double.IsFinite(strDmg))
                Add(Stat.MeleePhysicalDamagePlusPct, (long)Math.Clamp(strDmg, int.MinValue, int.MaxValue));
        }
        if (!noAllInherent && Get(InherentAttributeBonuses.NoDexterityBonuses) == 0)
        {
            Add(Stat.AccuracyRating, dex * (Get(Stat.DexterityAccuracyBonusGrantsAccuracyRatingPlus3PerDexterityInstead) != 0 ? 3L : 2L));
            if (!magebane && Get(Stat.GainNoInherentEvasionRatingPlusPctFromDexterity) == 0)
                Add(Stat.EvasionRatingPlusPct, dex / 5);
        }
        if (!noAllInherent && Get(InherentAttributeBonuses.NoIntelligenceBonuses) == 0)
        {
            if (Get(InherentAttributeBonuses.NoManaFromIntelligence) == 0) Add(Stat.BaseMaximumMana, intel / 2);
            Add(Stat.MaximumEnergyShieldPlusPct, intel / 5);
        }
        if (magebane) Add(Stat.BaseSpellSuppressionChancePct, dex / 15);

        var pools = new CharacterStats.Bonus(
            LifePerLevel: Get(LifeManaPoolSources.LifePerLevel), ManaPerLevel: Get(LifeManaPoolSources.ManaPerLevel),
            LifePerTenDexterity: Get(LifeManaPoolSources.LifePerTenDexterity),
            LifePerTenIntelligence: Get(LifeManaPoolSources.LifePerTenIntelligence),
            LifePerFourDexterity: Get(LifeManaPoolSources.LifePerFourDexterity),
            LifePerTwoIntelligence: Get(LifeManaPoolSources.LifePerTwoIntelligence),
            ManaPerTwoIntelligence: Get(LifeManaPoolSources.ManaPerTwoIntelligence));
        Add(Stat.BaseMaximumLife, LifeManaPoolSources.AdditionalLife(level, dex, intel, pools));
        Add(Stat.BaseMaximumMana, LifeManaPoolSources.AdditionalMana(level, intel, pools)
            + StrengthMana.Flat(str, Get(StrengthMana.PerFourStrength)));
        Add(Stat.AccuracyRating, (long)level * Get(Stat.AccuracyRatingPerLevel));
        Add(Stat.MaximumEnergyShieldPlusPct, (long)Get(AttributeDefenceSources.EnergyShieldPerTenStrength) * (str / 10));
        Add(Stat.EvasionRatingPlusPct, ((long)Get(AttributeDefenceSources.EvasionPerTenIntelligence)
            + Get(AttributeDefenceSources.MasteryEvasionPerTenIntelligence)) * (intel / 10));

        // Move the strength-block delta from the player block bucket to MonsterBaseBlockPct so Luminary's
        // MonsterBaseBlockPct + AdditionalBlockPct sum never double-counts it while MonsterModEffects still reads it.
        bool hadBlock = stats.TryGetValue(Stat.AdditionalBlockPct, out int beforeBlock);
        AttributeDefenceSources.Apply(stats, Program.Stats, str);
        long blockDelta = (long)Get(Stat.AdditionalBlockPct) - beforeBlock;
        if (blockDelta != 0)
        {
            Add(Stat.MonsterBaseBlockPct, blockDelta);
            if (hadBlock) stats[Stat.AdditionalBlockPct] = beforeBlock;
            else stats.Remove(Stat.AdditionalBlockPct);
        }
        AttributeOffenceSources.ApplyCompanionThresholds(stats, stats, str, dex, intel);
        AttributeOffenceSources.Apply(stats, Program.Stats, str, dex, intel);
        ApplyEldritchCombatSourceBonuses(stats, str, dex, conditions);

        // A divisor belongs to one weapon. Summing both copies first would halve the bonus.
        void AddFromHand(Item? source, uint key, uint target)
        {
            if (source is null || !stats.ContainsKey(key)) return;
            int divisor = ItemModStats.Sum([source], Program.Items.Mods).GetValueOrDefault(key);
            if (divisor > 0)
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target)
                    + Math.Max(0, stats.GetValueOrDefault(Stat.Strength)) / divisor);
        }
        AddFromHand(hands.Main, Stat.DamagePlus1PctPerXStrengthWhenInMainHand, Stat.DamagePlusPct);
        AddFromHand(hands.Off, Stat.PhysicalDamageReductionRatingPlus1PctPerXStrengthWhenInOffHand, Stat.PhysicalDamageReductionRatingPlusPct);
        AddFromHand(hands.Main, Stat.MaximumManaPlus1PctPerXStrengthWhenInMainHandFromFoulbornDoonCuebiyari, Stat.MaximumManaPlusPct);
        AddFromHand(hands.Off, Stat.EnergyShieldPlus1PctPerXStrengthWhenInOffHandFromFoulbornDoonCuebiyari, Stat.MaximumEnergyShieldPlusPct);

        // Level-based item bonuses use the mercenary's level, even in a lower-level area.
        void AddPerLevel(uint source, uint target)
        {
            if (stats.TryGetValue(source, out int coefficient) && coefficient != 0)
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + (long)coefficient * level);
        }
        AddPerLevel(Stat.AttackDamagePlusPctPerLevel, Stat.AttackDamagePlusPct);
        AddPerLevel(Stat.SpellDamagePlusPctPerLevel, Stat.SpellDamagePlusPct);
        AddPerLevel(Stat.ElementalDamagePlusPctPerLevel, Stat.ElementalDamagePlusPct);
        AddPerLevel(Stat.ChaosDamagePlusPctPerLevel, Stat.ChaosDamagePlusPct);
        AddPerLevel(Stat.CriticalStrikeChancePlusPctPerLevel, Stat.CriticalStrikeChancePlusPct);
        AddPerLevel(Stat.EnergyShieldPerLevel, Stat.BaseMaximumEnergyShield);
        AddPerLevel(Stat.BasePhysicalDamagePctToConvertToChaosPerLevel, Stat.BasePhysicalDamagePctToConvertToChaos);
    }

    internal static WeaponHand? DuelWeapon(SkillCatalog catalog, IReadOnlyList<Worn> equipment, byte level)
    {
        var loadout = ApplyEquipmentMods([], ToInventoryItems(equipment), Presence.None, duel: true);
        WeaponHand? offHand = null;
        foreach (var worn in equipment)
            if (worn.Slot is MercenaryGear.MainHand or MercenaryGear.OffHand
                && Program.Items.ByHash(worn.Item.TypeHash) is { } basis
                && BuildWeaponHand(catalog, worn.Item, basis, loadout.Hands, loadout.Flags, level) is { } hand)
            {
                if (worn.Slot == MercenaryGear.MainHand) return hand;
                offHand = hand;
            }
        return offHand;
    }

    static WeaponHand? BuildWeaponHand(SkillCatalog skillCatalog, Item item, ItemCatalog.BaseType bt,
        ConditionalHandSlots hands, IReadOnlyDictionary<string, bool> flags, byte mercLevel)
    {
        if (skillCatalog.WeaponBase(bt.Row) is not var (ms, min, max, range)) return null;
        var hand = new StatConditions.Subject(Value: key => hands.Value(item, key), Flags: flags);
        var calc = ItemWeaponStats.Calculate(item, (ms, min, max, range), Program.Items.Mods, hand, Stats.Has, mercLevel);
        var local = SupportedAttackDamage.WeaponSources(item, Program.Items.Mods, hand, Stats.Has);
        if (hands.Value(item, "in_off_hand") != 1)
            local.Remove(Stat.LocalChillOnHitMsIfInOffHand);
        int baseCrit = AddedBaseCriticalStrike.LocalWeaponChance(
            Program.Items.WeaponCritical(bt),
            local.GetValueOrDefault(Stat.LocalCriticalStrikeChance),
            local.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct),
            local.GetValueOrDefault(Stat.LocalWeaponCritChanceIs100) != 0);
        if (baseCrit <= 0) baseCrit = MonsterModEffects.DefaultBaseCriticalChance;
        int effRange = Math.Max(1, range + local.GetValueOrDefault(Stat.LocalWeaponRangePlus));
        bool isBow = string.Equals(bt.Class, "Bow", StringComparison.OrdinalIgnoreCase);
        bool isWand = string.Equals(bt.Class, "Wand", StringComparison.OrdinalIgnoreCase);
        bool isTwoHand = TwoHandClasses.Contains(bt.Class);
        return new WeaponHand(calc.Damage, calc.AttackMs, baseCrit, effRange, bt.Class,
            isBow, isWand, IsMelee: !isBow && !isWand, isTwoHand) { LocalStats = local };
    }

    internal static ComputedStats ComputeEquipped(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items, bool isPermanent,
        IReadOnlyList<MercenaryTables.RolledSkill>? skills, IReadOnlyDictionary<uint, int>? receivedAuras,
        bool esRecharging, Presence nearby) =>
        ComputeActive(player, kind, build, mercLevel, areaLevel, items, isPermanent, skills, receivedAuras,
            esRecharging, nearby, default);

    internal static ComputedStats ComputeActive(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items, bool isPermanent,
        IReadOnlyList<MercenaryTables.RolledSkill>? skills, IReadOnlyDictionary<uint, int>? receivedAuras,
        bool esRecharging, Presence nearby, (int Endurance, int Frenzy, int Power) charges) =>
        ComputeInCombat(player, kind, build, mercLevel, areaLevel, items, isPermanent, skills, receivedAuras,
            esRecharging, nearby, charges, NoEvents);

    internal static ComputedStats ComputeInCombat(Player player, MercenaryTables.Class kind, MercenaryTables.Build build,
        byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items, bool isPermanent,
        IReadOnlyList<MercenaryTables.RolledSkill>? skills, IReadOnlyDictionary<uint, int>? receivedAuras,
        bool esRecharging, Presence nearby, (int Endurance, int Frenzy, int Power) charges,
        IReadOnlySet<string> recent, Wearer wearer = Wearer.None) =>
        ComputeInCombat(player, kind, build, mercLevel, areaLevel, items, isPermanent, skills, receivedAuras,
            esRecharging, nearby, charges, recent, wearer, hasExistingBuff: null);

    internal static ComputedStats ComputeInCombat(Player player, MercenaryTables.Class kind,
        MercenaryTables.Build build, byte mercLevel, byte areaLevel, IReadOnlyList<InventoryItem> items,
        bool isPermanent, IReadOnlyList<MercenaryTables.RolledSkill>? skills,
        IReadOnlyDictionary<uint, int>? receivedAuras, bool esRecharging, Presence nearby,
        (int Endurance, int Frenzy, int Power) charges, IReadOnlySet<string> recent, Wearer wearer,
        Func<ushort, bool>? hasExistingBuff)
    {
        using var itemLeagueScope = new GameEvents.ItemLeagueScope(player);
        var stats = MercenaryTables.EvaluateExtraStats(build, mercLevel, areaLevel);
        var (equipment, equipped, hands, flags, conditions, events, watchedWearer) = ApplyEquipmentMods(stats, items, nearby, duel: false, recent, wearer);
        var watched = RequiredPresence(equipped);
        // The players' auras reaching it (Game.AllyAuraStats): part of its stats, so its combat and its Defence panel agree.
        if (receivedAuras is not null)
            foreach (var (k, v) in receivedAuras)
                stats[k] = ActorScale.Saturate((long)stats.GetValueOrDefault(k) + v);

        // Local armour / evasion / energy shield from equipped Armour items, and local weapon/quiver/shield stats
        int gearArmour = 0, gearEvasion = 0, gearEs = 0, gearBlock = 0;
        long gearWard = 0;
        int shieldArmour = 0, shieldEvasion = 0, shieldEs = 0;
        WeaponHand? mainHand = null, offHand = null;
        bool hasShield = false, hasQuiver = false, hasActionSpeedFloorAura = false, hasPerquilsToeAura = false;
        int squirmingTerrorWorms = 0;
        var skillCatalog = SkillsFor(player);


        foreach (var (equipRow, invItem) in equipment)
        {
            var item = invItem.Item;
            if (Program.Items.ByHash(item.TypeHash) is not { } bt) continue;

            if (equipRow == PlayerInventories.Weapon1)
            {
                mainHand ??= BuildWeaponHand(skillCatalog, item, bt, hands, flags, mercLevel);
            }
            else if (equipRow == PlayerInventories.Offhand1)
            {
                if (bt.ClassRow == MercenaryTables.ShieldClassRow) hasShield = true;
                else if (bt.ClassRow == MercenaryTables.QuiverClassRow) hasQuiver = true;
                else offHand ??= BuildWeaponHand(skillCatalog, item, bt, hands, flags, mercLevel);
            }

            if (equipRow == PlayerInventories.Boots)
            {
                const uint nearbyScorch = Stat.LocalDisplayNearbyEnemiesScorched;
                const int nearbyScorchTemplate = 471;
                int scorch = ItemModStats.LocalAuraParameter(item, Program.Items.Mods, nearbyScorchTemplate, nearbyScorch);
                if (scorch != 0) stats[nearbyScorch] = scorch;
                AddLocalStat(stats, item, Stat.LocalDisplayTriggerDeathWalkOnEquipLevel);
            }
            if (equipRow == PlayerInventories.Gloves)
                AddLocalStat(stats, item, Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou);
            AddLocalStat(stats, item, Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire);
            AddLocalStat(stats, item, Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies);
            if (!hasActionSpeedFloorAura
                && ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalDisplayNearbyAlliesActionSpeedCannotBeReducedBelowBase) != 0)
                hasActionSpeedFloorAura = true;
            if (!hasPerquilsToeAura
                && ItemModStats.ModifierStatValue(item, Program.Items.Mods, Stat.LocalDisplayNearbyAlliesExtraDamageRolls) > 0)
                hasPerquilsToeAura = true;

            if (!bt.Components.Contains("Armour")) continue;
            var (itemArm, itemEva, itemEs, itemBlock) = ArmourDefences(item, bt);
                if (Program.Items.Defences(bt) is { } defs) gearWard += ItemDefences.Ward(item, defs, Program.Items.Mods);
            gearArmour += itemArm;
            gearEvasion += itemEva;
            gearEs += itemEs;
            if (equipRow == PlayerInventories.Offhand1 && bt.ClassRow == MercenaryTables.ShieldClassRow)
            {
                shieldArmour = itemArm;
                shieldEvasion = itemEva;
                shieldEs = itemEs;
                AddShieldConversions(stats, itemArm, itemEva, itemEs);
            }
            gearBlock += itemBlock;
        }
        foreach (var item in equipped)
            if (ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalDisplaySummonWrithingWormEvery2000Ms) is > 0 and var worms)
                squirmingTerrorWorms += worms;
        bool isDualWielding = mainHand is not null && offHand is not null;
        if (isDualWielding)
        {
            stats[Stat.IsDualWielding] = 1;
            gearBlock += 20 + stats.GetValueOrDefault(Stat.BlockWhileDualWieldingPct)
                + stats.GetValueOrDefault(Stat.DualWieldOrShieldBlockPct);
        }
        else if (hasShield)
        {
            gearBlock += stats.GetValueOrDefault(Stat.DualWieldOrShieldBlockPct);
        }
        var weapons = new EquippedWeapons(mainHand, offHand, hasShield, hasQuiver, isDualWielding,
            shieldArmour, shieldEvasion, shieldEs);
        if (gearArmour > 0) stats[Stat.BasePhysicalDamageReductionRating] = stats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + gearArmour;
        if (gearEvasion > 0) stats[Stat.BaseEvasionRating] = stats.GetValueOrDefault(Stat.BaseEvasionRating) + gearEvasion;
        if (gearEs > 0) stats[Stat.BaseMaximumEnergyShield] = stats.GetValueOrDefault(Stat.BaseMaximumEnergyShield) + gearEs;
        if (gearBlock > 0) stats[Stat.MonsterBaseBlockPct] = stats.GetValueOrDefault(Stat.MonsterBaseBlockPct) + gearBlock;

        var area = MapStatsOf(player);
        var shrine = isPermanent ? MonsterModSet.None : EncounterShrine(player, area, 0, MonsterModSet.None);
        foreach (var (key, value) in shrine.Effects.Ids)
            stats[key] = key == Stat.HasShrineEffect ? Math.Max(stats.GetValueOrDefault(key), value)
                : ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
        // Apply module-owned companion gear effects (e.g. Screams of the Desiccated, Blunderbore, The Gull) before
        // charge caps/scaling so Resonating shrine's max charges flow into charge limits and per-charge items.
        Func<ushort, bool>? existingShrine = shrine.ShrineBuffRows is { Count: > 0 } encounterRows
            ? hasExistingBuff is not null
                ? row => encounterRows.Contains(row) || hasExistingBuff(row)
                : encounterRows.Contains
            : hasExistingBuff;
        stats = GameEvents.ApplyCompanionStatSources(
            player, stats, affectedByFlasks: false, hasExistingBuff: existingShrine);

        if (stats.GetValueOrDefault(Stat.LifeAndEnergyShieldRecoveryRatePlusPct) is int sharedRecovery and not 0)
        {
            AddBonus(Stat.LifeRecoveryRatePlusPct, sharedRecovery);
            AddBonus(Stat.EnergyShieldRecoveryRatePlusPct, sharedRecovery);
        }

        int Maximum(ChargeType type) => MonsterChargeLimit(stats, type);
        int Effective(ChargeType type) => MonsterEffectiveCharges(stats, charges, type);
        bool CountsAsMax(ChargeType type) => ChargeScaling.CountsAsMaximum(type, key => stats.GetValueOrDefault(key));
        int Permanent(ChargeType type) => MonsterEffectiveCharges(stats, default, type);
        int Held(ChargeType type) => CompanionHeldCharges(stats, charges, type);
        bool Converted(ChargeType type) => stats.GetValueOrDefault(Charges.ConversionFlag(type)) != 0;
        static uint MapMercenaryChargeTarget(uint stat) => stat switch
        {
            Stat.AdditionalBlockPct => Stat.MonsterBaseBlockPct,
            Stat.AdditionalSpellBlockPct => Stat.BaseSpellBlockPct,
            _ => stat,
        };
        bool watchCharges = ApplyMaximumChargeGear(stats, stats, Effective, Maximum, guardian: false,
            countsAsMaximum: CountsAsMax, mapTarget: MapMercenaryChargeTarget);
        bool brutal = Converted(ChargeType.Endurance);
        bool affliction = Converted(ChargeType.Frenzy);
        bool absorption = Converted(ChargeType.Power);
        if (brutal || affliction || absorption)
        {
            watchCharges = true;
            if (brutal) stats[Stat.CurrentBrutalCharges] = Held(ChargeType.Endurance);
            if (affliction)
            {
                stats[Stat.CurrentAfflictionCharges] = Held(ChargeType.Frenzy);
                stats[Stat.AilmentDamagePlusPctFinalPerAfflictionCharge] = ActorScale.Saturate(
                    (long)stats.GetValueOrDefault(Stat.AilmentDamagePlusPctFinalPerAfflictionCharge)
                    + PanelStatDefaults.Default(Stat.AilmentDamagePlusPctFinalPerAfflictionCharge));
            }
            if (absorption) stats[Stat.CurrentAbsorptionCharges] = Held(ChargeType.Power);
        }
        if (brutal || ChargeEffects.HasAny(stats, ChargeScaling.RuleStats))
        {
            watchCharges = true;
            // EvaluateCompanionOffence checks no-frenzy damage at attack time and Luminary.CompanionHitResistance
            // checks no-endurance max resistance at hit time; expanding either here would double-count in combat.
            int Source(uint key) => key is Stat.DamageWhileNoFrenzyChargesPlusPct
                or Stat.AdditionalMaximumAllResistancesPctWithNoEnduranceCharges ? 0
                : brutal && key is Stat.ChanceToDealTripleDamagePctPerBrutalCharge or Stat.StunThresholdPlusPctPerBrutalCharge
                    ? ActorScale.Saturate((long)stats.GetValueOrDefault(key) + PanelStatDefaults.Default(key))
                    : stats.GetValueOrDefault(key);
            foreach (var (key, bonus) in ChargeEffects.Expand(Source, Held, Converted,
                ChargeScaling.Rules, maximum: Maximum, includePhysicalReduction: false, countsAsMax: CountsAsMax))
            {
                uint target = MapMercenaryChargeTarget(key);
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + bonus);
            }
        }
        if (HasItemChargeEffects(stats))
        {
            watchCharges = true;
            foreach (var (key, bonus) in ItemChargeDefences.Expand(key => stats.GetValueOrDefault(key), Effective, static _ => false))
            {
                uint target = MapMercenaryChargeTarget(key);
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + bonus);
            }
            foreach (var (key, bonus) in ItemChargeDamage.Expand(key => stats.GetValueOrDefault(key), Effective, static _ => false))
            {
                uint target = MapMercenaryChargeTarget(key);
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + bonus);
            }
        }
        if (stats.GetValueOrDefault(Stat.BaseShouldHaveOnslaughtFromStat) != 0
            || (wearer & Wearer.LowLife) != 0 && stats.GetValueOrDefault(Stat.GainOnslaughtWhileOnLowLife) != 0
            || stats.GetValueOrDefault(Stat.GainOnslaughtWhileYouHaveFortify) != 0)
            ApplyMercenaryOnslaught(stats);
        if (stats.GetValueOrDefault(Stat.GainOnslaughtWhileAtMaximumEnduranceCharges) != 0)
        {
            watchCharges = true;
            if (StandardChargesAtMaximum(Effective(ChargeType.Endurance), Maximum(ChargeType.Endurance),
                    Converted(ChargeType.Endurance), CountsAsMax(ChargeType.Endurance)))
                ApplyMercenaryOnslaught(stats);
        }
        // The panel and combat share these permanent bonuses. Temporary stats add only charges above this floor.
        if (Permanent(ChargeType.Endurance) is > 0 and var countedEndurance)
        {
            stats[Stat.BaseResistAllElementsPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseResistAllElementsPct) + 15L * countedEndurance);
            stats[Stat.BaseAdditionalPhysicalDamageReductionPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct) + 15L * countedEndurance);
        }
        if (Permanent(ChargeType.Frenzy) is > 0 and var countedFrenzy)
        {
            stats[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackSpeedPlusPct) + 15L * countedFrenzy);
            stats[Stat.BaseCastSpeedPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + 15L * countedFrenzy);
            stats[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + 5L * countedFrenzy);
        }
        if (Permanent(ChargeType.Power) is > 0 and var countedPower)
            stats[Stat.CriticalStrikeChancePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct) + 200L * countedPower);
        ApplyEquippedAttributes(stats, mercLevel, conditions, hands, LeagueFor(player));

        // Count only actual equipped slots (not synthetic Kalandra's Touch reflected ring copies).
        int uniqueCount = equipment.Count(slot => slot.Item.Item.Rarity == ItemRarity.Unique);
        var bonuses = LuminaryBonusesOf(player);
        var clientStats = new Dictionary<uint, int>();

        // Permanent mercenary Luminary scaling & client mirror stats (temporary mercenaries never receive Luminary bonuses)
        if (isPermanent)
        {
            stats[Stat.IsPermanentMercenary] = 1;
            if (bonuses.MaxLifeIncreasedPct != 0)
                stats[Stat.MaximumLifePlusPct] = stats.GetValueOrDefault(Stat.MaximumLifePlusPct) + bonuses.MaxLifeIncreasedPct;
            if (bonuses.DamageIncreasedPct != 0)
                stats[Stat.DamagePlusPct] = stats.GetValueOrDefault(Stat.DamagePlusPct) + bonuses.DamageIncreasedPct;
            int damagePenalty = bonuses.MercenaryDamagePenalty(mercLevel);
            if (damagePenalty != 0)
                stats[Stat.DamagePlusPctFinalFromLuminary] = damagePenalty;
            if (bonuses.DamageMorePerUniquePct != 0)
                stats[Stat.DamagePlusPctFinalPerEquippedUnique] = bonuses.DamageMorePerUniquePct * uniqueCount;
            if (bonuses.TauntOnHitPct > 0)
                stats[Stat.ChanceToTauntOnHitPct] = stats.GetValueOrDefault(Stat.ChanceToTauntOnHitPct) + bonuses.TauntOnHitPct;

            foreach (var (key, value) in LuminaryCompanionStats(player, mercLevel, uniqueCount, isPermanent: true))
                clientStats[key] = value;

            // Ensure all 7 unique-slot flags (0x59a1..0x59a7) are explicitly written (including 0s when unallocated, or 1s under Phase 2 mod override)
            var rules = GameEvents.ResolveCompanionRules(player, bonuses.CanHavePermanentFollower);
            foreach (var (uStat, allowed) in new (uint, bool)[]
            {
                (Stat.MercenaryCanUseUniqueRing, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueRing),
                (Stat.MercenaryCanUseUniqueAmulet, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueAmulet),
                (Stat.MercenaryCanUseUniqueBelt, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueBelt),
                (Stat.MercenaryCanUseUniqueHelmet, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueHelmet),
                (Stat.MercenaryCanUseUniqueBoots, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueBoots),
                (Stat.MercenaryCanUseUniqueGloves, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueGloves),
                (Stat.MercenaryCanUseUniqueWeaponsShieldsAndQuivers, rules.AllowAllUniqueSlots || bonuses.CanUseUniqueWeaponsShieldsAndQuivers),
            })
            {
                clientStats[uStat] = allowed ? 1 : 0;
            }
        }
        else
        {
            clientStats[Stat.IsPermanentMercenary] = 0;
        }

        AddMapMercenaryStats(stats, area, foundInMap: !isPermanent, allied: true);

        // Compute effective Life, Mana, ES, Armour, Evasion, and Resistances for client Defence tab (0x1405a8620)
        var variety = Monsters.Find(kind.AlliedPath) ?? Monsters.Find(kind.Path);
        int varietyBaseLife = (variety is not null ? Monsters.BaseLife(variety, mercLevel) : null) ?? Math.Max(100, mercLevel * 45);
        int baseLife = Math.Max(1, ActorScale.Saturate((long)varietyBaseLife + stats.GetValueOrDefault(Stat.BaseMaximumLife)));
        // "+X to Armour and Evasion Rating" adds X to each rating, for the panel and for combat alike.
        MonsterModEffects.FoldArmourAndEvasion(stats);
        int allPoolsPct = stats.GetValueOrDefault(Stat.MaximumLifeManaAndEnergyShieldPlusPct);
        if (allPoolsPct != 0)
        {
            stats[Stat.MaximumLifePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.MaximumLifePlusPct) + allPoolsPct);
            stats[Stat.MaximumManaPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.MaximumManaPlusPct) + allPoolsPct);
            stats[Stat.MaximumEnergyShieldPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.MaximumEnergyShieldPlusPct) + allPoolsPct);
        }
        var modEffects = new MonsterModEffects(stats);
        uint maxLife;
        if (stats.GetValueOrDefault(Stat.KeystoneChaosInoculation) != 0)
        {
            maxLife = 1u;
        }
        else
        {
            double computedLife = modEffects.MaxLife(baseLife, mercLevel);
            if (stats.GetValueOrDefault(Stat.KeystoneBloodMagic) != 0)
                computedLife *= 1.0 + BloodMagic.LifeMorePct / 100.0;
            maxLife = (uint)Math.Clamp((long)Math.Floor(computedLife), 1L, int.MaxValue);
        }

        int maxMana = global::Game.MonsterMaximumMana(stats.GetValueOrDefault);

        // CompanionRegenerationPerMinute handles shield thresholds on each tick.
        MaximumPoolItemSources.Apply(new PlainStatMap(stats), Program.Stats, maxLife, (uint)maxMana);
        // Scale from the wearer's final pools, including any keystone overrides.
        void AddBonus(uint key, long amount)
        {
            if (amount != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + amount);
        }
        AddBonus(Stat.BaseEvasionRating, (long)stats.GetValueOrDefault(Stat.EvasionRatingPlusPer10PlayerLife) * (maxLife / 10));
        AddBonus(Stat.EvasionRatingPlusPct, (long)stats.GetValueOrDefault(Stat.EvasionRatingPlusPctPer500MaximumMana) * (maxMana / 500));

        int baseEs = stats.GetValueOrDefault(Stat.BaseMaximumEnergyShield);
        int incEs = stats.GetValueOrDefault(Stat.MaximumEnergyShieldPlusPct);
        if (stats.GetValueOrDefault(Stat.AdditiveEnergyShieldModifiersApplyToSpellDamageAt30PctValue) != 0)
            stats[Stat.SpellDamagePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.SpellDamagePlusPct) + incEs * 30L / 100);
        int globalDefences = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.GlobalDefencesPlusPct)
            + stats.GetValueOrDefault(Stat.CombinedGlobalDefencesPlusPct));
        bool faithguard = stats.GetValueOrDefault(Stat.EnergyShieldAdditiveModifiersInsteadApplyToWard) != 0;
        int incWard = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.WardPlusPct) + globalDefences + (faithguard ? incEs : 0));
        uint maxWard = WardState.Max(gearWard + stats.GetValueOrDefault(Stat.BaseWard), incWard);
        int effectiveIncEs = faithguard ? 0 : ActorScale.Saturate((long)incEs + globalDefences);
        bool noShield = stats.GetValueOrDefault(Stat.NoEnergyShield) != 0
            || stats.GetValueOrDefault(Stat.YouHaveNoArmourOrEnergyShield) != 0
            || stats.GetValueOrDefault(Stat.KeystoneMiracleOfThaumaturgy) != 0
            || stats.GetValueOrDefault(Stat.KeystoneVoranasAdaption) != 0;
        int fromLife = stats.GetValueOrDefault(Stat.MaximumEnergyShieldIsXPctOfMaximumLife);
        uint maxEs = noShield ? 0
            : fromLife > 0 ? (uint)Math.Min(int.MaxValue, (long)maxLife * fromLife / 100)
            : (uint)Math.Clamp(Math.Round(baseEs * Math.Max(0, 1 + effectiveIncEs / 100.0)), 0, int.MaxValue);

        int sharedDefences = ActorScale.Saturate((long)globalDefences
            + stats.GetValueOrDefault(Stat.CombinedArmourAndEvasionRatingPlusPct)
            + stats.GetValueOrDefault(Stat.EvasionAndPhysicalDamageReductionRatingPlusPct));
        bool noArmour = stats.GetValueOrDefault(Stat.YouHaveNoArmourOrEnergyShield) != 0
            || stats.GetValueOrDefault(Stat.NoPhysicalDamageReductionRating) != 0;
        int baseArmour = stats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating);
        int incArmour = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.PhysicalDamageReductionRatingPlusPct) + sharedDefences);
        int finalArmour = noArmour ? 0 : Math.Max(0, (int)Math.Round(baseArmour * Math.Max(0, 1 + incArmour / 100.0)
            * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.DeterminationAuraArmourPlusPctFinal) / 100.0)));

        int baseEvasion = (Monsters.BaseEvasion(mercLevel) ?? 0) + stats.GetValueOrDefault(Stat.BaseEvasionRating);
        int incEvasion = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.EvasionRatingPlusPct) + sharedDefences);
        if (stats.GetValueOrDefault(Stat.AdditiveEvasionIncreaseModifiersApplyToSpellDamageAtPctValue) is int evasionSpellShare and not 0)
            stats[Stat.SpellDamagePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.SpellDamagePlusPct)
                + (long)incEvasion * evasionSpellShare / 100);
        int finalEvasion = Math.Max(0, (int)Math.Round(baseEvasion * Math.Max(0, 1 + incEvasion / 100.0)
            * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.GraceAuraEvasionRatingPlusPctFinal) / 100.0)));

        int allEle = stats.GetValueOrDefault(Stat.BaseResistAllElementsPct);
        int maxAll = stats.GetValueOrDefault(Stat.AdditionalMaximumAllResistancesPct)
            + (Effective(ChargeType.Endurance) == 0
                ? stats.GetValueOrDefault(Stat.AdditionalMaximumAllResistancesPctWithNoEnduranceCharges) : 0); // chaos too (Resistance shrine)
        int maxAllEle = maxAll + stats.GetValueOrDefault(Stat.AdditionalMaximumAllElementalResistancesPct);
        int baseFireRes = HitMitigation.Resistance(Monsters, variety, mercLevel, DamageType.Fire).Value;
        int baseColdRes = HitMitigation.Resistance(Monsters, variety, mercLevel, DamageType.Cold).Value;
        int baseLightRes = HitMitigation.Resistance(Monsters, variety, mercLevel, DamageType.Lightning).Value;
        int baseChaosRes = HitMitigation.Resistance(Monsters, variety, mercLevel, DamageType.Chaos).Value;
        int allResPct = stats.GetValueOrDefault(Stat.AllDamageResistancePlusPct);
        long eleResPct = (long)allResPct + stats.GetValueOrDefault(Stat.ElementalDamageResistancePlusPct);
        int fireResPct = stats.GetValueOrDefault(Stat.FireDamageResistancePlusPct);
        long sharedFireResPct = (long)fireResPct
            * stats.GetValueOrDefault(Stat.ModifiersToFireResistanceAlsoApplyToColdLightningResistanceAtPctValue) / 100;
        static int ScaleRes(int total, long pct) => pct == 0 ? total
            : (int)Math.Clamp((decimal)total * Math.Max(0L, 100L + pct) / 100m, int.MinValue, int.MaxValue);
        int uncappedFire = ScaleRes(baseFireRes + allEle + stats.GetValueOrDefault(Stat.BaseFireDamageResistancePct),
            eleResPct + fireResPct);
        int uncappedCold = ScaleRes(baseColdRes + allEle + stats.GetValueOrDefault(Stat.BaseColdDamageResistancePct),
            eleResPct + sharedFireResPct + stats.GetValueOrDefault(Stat.ColdDamageResistancePlusPct));
        int uncappedLight = ScaleRes(baseLightRes + allEle + stats.GetValueOrDefault(Stat.BaseLightningDamageResistancePct),
            eleResPct + sharedFireResPct + stats.GetValueOrDefault(Stat.LightningDamageResistancePlusPct));
        int uncappedChaos = ScaleRes(baseChaosRes + stats.GetValueOrDefault(Stat.BaseChaosDamageResistancePct), allResPct);

        int maxFire = Math.Clamp(75 + maxAllEle + stats.GetValueOrDefault(Stat.BaseMaximumFireDamageResistancePct), -100, 90);
        int maxCold = Math.Clamp(75 + maxAllEle + stats.GetValueOrDefault(Stat.BaseMaximumColdDamageResistancePct), -100, 90);
        int maxLight = Math.Clamp(75 + maxAllEle + stats.GetValueOrDefault(Stat.BaseMaximumLightningDamageResistancePct), -100, 90);
        int maxChaos = Math.Clamp(75 + maxAll + stats.GetValueOrDefault(Stat.BaseMaximumChaosDamageResistancePct), -100, 90);

        int cappedFire = Math.Min(uncappedFire, maxFire);
        int cappedCold = Math.Min(uncappedCold, maxCold);
        int cappedLight = Math.Min(uncappedLight, maxLight);
        int cappedChaos = Math.Min(uncappedChaos, maxChaos);

        // Full character sheet: every resolved stat plus the final pools, defences, resistances and mercenary/minion
        // flags. Retail's allied create carries ~155-176 stats (Level, weapon types, gear/damage/attribute stats, capped
        // and uncapped resistances, CannotDie, IsPlayerMinion and IsHiredMercenary), not only the Defence tab deltas.
        foreach (var (key, value) in stats)
            if (value != 0) clientStats[key] = value;
        if (stats.GetValueOrDefault(Stat.OvercappedFireResistanceGainAsFirePenetration) != 0)
        {
            int overcapFirePen = Math.Min(200, DamageModel.Overcap(uncappedFire, maxFire));
            if (overcapFirePen > 0)
                clientStats[Stat.BaseReduceEnemyFireResistancePct] = ActorScale.Saturate(
                    (long)clientStats.GetValueOrDefault(Stat.BaseReduceEnemyFireResistancePct) + overcapFirePen);
        }

        int mainWeaponType = WeaponTypeStats.Of(weapons.MainHand?.ItemClass);
        int offWeaponType = weapons.OffHand is not null ? WeaponTypeStats.Of(weapons.OffHand.ItemClass)
            : hasShield ? WeaponTypeStats.Shield : WeaponTypeStats.EmptyHand;
        int attackSpeedPct = stats.GetValueOrDefault(Stat.AttackSpeedPlusPct)
            + stats.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct);
        int castSpeedPct = stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct)
            + stats.GetValueOrDefault(Stat.CastSpeedPlusPct)
            + stats.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPct);
        int critMultiplier = 150 + stats.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus);

        void HandStats(bool main, WeaponHand hand)
        {
            var physical = hand.LocalDamage[DamageType.Physical];
            int minPhys = (int)Math.Floor(physical.Min), maxPhys = (int)Math.Floor(physical.Max);
            int minTotal = (int)Math.Floor(hand.LocalDamage.MinTotal), maxTotal = (int)Math.Floor(hand.LocalDamage.MaxTotal);
            int ms = Math.Max(1, hand.AttackMs), range = Math.Max(1, hand.Range);
            int accuracy = stats.GetValueOrDefault(Stat.AccuracyRating);
            if (main)
            {
                clientStats[Stat.MainHandMinimumPhysicalDamage] = minPhys;
                clientStats[Stat.MainHandMaximumPhysicalDamage] = maxPhys;
                clientStats[Stat.MainHandMinimumTotalDamage] = minTotal;
                clientStats[Stat.MainHandMaximumTotalDamage] = maxTotal;
                clientStats[Stat.MainHandBaseWeaponAttackDurationMs] = ms;
                clientStats[Stat.MainHandTotalBaseWeaponAttackDurationMs] = ms;
                clientStats[Stat.MainHandBaseMaximumAttackDistance] = range;
                clientStats[Stat.MainHandMaximumAttackDistance] = range;
                clientStats[Stat.MainHandMinimumAttackDistance] = 0;
                clientStats[Stat.MainHandAccuracyRating] = accuracy;
                clientStats[Stat.MainHandAttackSpeedPlusPct] = attackSpeedPct;
                clientStats[Stat.MainHandCriticalStrikeChance] = hand.BaseCritPermyriad;
                clientStats[Stat.MainHandCriticalStrikeMultiplier] = critMultiplier;
            }
            else
            {
                clientStats[Stat.OffHandMinimumPhysicalDamage] = minPhys;
                clientStats[Stat.OffHandMaximumPhysicalDamage] = maxPhys;
                clientStats[Stat.OffHandMinimumTotalDamage] = minTotal;
                clientStats[Stat.OffHandMaximumTotalDamage] = maxTotal;
                clientStats[Stat.OffHandBaseWeaponAttackDurationMs] = ms;
                clientStats[Stat.OffHandTotalBaseWeaponAttackDurationMs] = ms;
                clientStats[Stat.OffHandBaseMaximumAttackDistance] = range;
                clientStats[Stat.OffHandMaximumAttackDistance] = range;
                clientStats[Stat.OffHandMinimumAttackDistance] = 0;
                clientStats[Stat.OffHandAccuracyRating] = accuracy;
                clientStats[Stat.OffHandAttackSpeedPlusPct] = attackSpeedPct;
                clientStats[Stat.OffHandCriticalStrikeChance] = hand.BaseCritPermyriad;
                clientStats[Stat.OffHandCriticalStrikeMultiplier] = critMultiplier;
            }
        }
        if (weapons.MainHand is { } mainWeapon) HandStats(true, mainWeapon);
        if (weapons.OffHand is { } offWeapon) HandStats(false, offWeapon);

        int lifeRegenPct = stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct);
        int lifeRegenFlat = stats.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute);
        int lifeRegenPerMinute = (int)Math.Min(int.MaxValue, Math.Max(0L,
            (long)Math.Floor(Math.Max(0, maxLife) * Math.Max(0, lifeRegenPct) / 100.0) + lifeRegenFlat));
        int manaRegenPct = stats.GetValueOrDefault(Stat.ManaRegenerationRatePerMinutePct);
        int manaRegenFlat = stats.GetValueOrDefault(Stat.BaseManaRegenerationRatePerMinute);
        int manaRegenPerMinute = (int)Math.Min(int.MaxValue, Math.Max(0L,
            (long)Math.Floor(Math.Max(0, maxMana) * Math.Max(0, manaRegenPct) / 100.0) + manaRegenFlat));
        int esRechargePerMinute = (int)Math.Clamp(Math.Floor(
            EnergyShield.ShieldRechargePerMinute(maxEs, stat => stats.GetValueOrDefault(stat))), 0, int.MaxValue);
        int esRecoveryPerMinute = (int)Math.Clamp(Math.Floor(
            EnergyShield.PredictionPerMinute(maxEs, stat => stats.GetValueOrDefault(stat), esRecharging)), 0, int.MaxValue);

        clientStats[Stat.Level] = mercLevel;
        clientStats[Stat.MainHandWeaponType] = mainWeaponType;
        clientStats[Stat.OffHandWeaponType] = offWeaponType;
        clientStats[Stat.IsDualWielding] = isDualWielding ? 1 : 0;
        clientStats[Stat.IsHiredMercenary] = 1;
        clientStats[Stat.IsPlayerMinion] = 1;
        clientStats[Stat.IsSemanticMinion] = 1;
        clientStats[Stat.CannotDie] = 1;
        clientStats[Stat.CastSpeedPlusPct] = castSpeedPct;
        clientStats[Stat.SpellCriticalStrikeChance] = Math.Max(0,
            MonsterModEffects.DefaultBaseCriticalChance + stats.GetValueOrDefault(Stat.BaseSpellCriticalStrikeChance));
        clientStats[Stat.SpellCriticalStrikeMultiplier] = critMultiplier;
        clientStats[Stat.SecondaryCriticalStrikeMultiplier] = critMultiplier;
        clientStats[Stat.TotalBaseEvasionRating] = baseEvasion;
        clientStats[Stat.TotalLifeRecoveryPerMinuteFromRegeneration] = lifeRegenPerMinute;
        clientStats[Stat.LifeRecoveryPerMinute] = lifeRegenPerMinute;
        clientStats[Stat.TotalManaRecoveryPerMinuteFromRegeneration] = manaRegenPerMinute;
        clientStats[Stat.ManaRecoveryPerMinute] = manaRegenPerMinute;
        clientStats[Stat.EnergyShieldRechargeRatePerMinute] = esRechargePerMinute;
        clientStats[Stat.EnergyShieldRecoveryPerMinute] = esRecoveryPerMinute;
        clientStats[Stat.OnLowLife] = 0;
        clientStats[Stat.MaximumLife] = (int)Math.Min(int.MaxValue, maxLife);
        clientStats[Stat.MaximumMana] = maxMana;
        clientStats[Stat.MaximumEnergyShield] = (int)Math.Min(int.MaxValue, maxEs);
        if (maxWard > 0) clientStats[Stat.Ward] = (int)maxWard;
        clientStats[Stat.PhysicalDamageReductionRating] = finalArmour;
        clientStats[Stat.EvasionRating] = finalEvasion;
        clientStats[Stat.FireDamageResistancePct] = cappedFire;
        clientStats[Stat.ColdDamageResistancePct] = cappedCold;
        clientStats[Stat.LightningDamageResistancePct] = cappedLight;
        clientStats[Stat.ChaosDamageResistancePct] = cappedChaos;
        clientStats[Stat.UncappedFireDamageResistancePct] = uncappedFire;
        clientStats[Stat.UncappedColdDamageResistancePct] = uncappedCold;
        clientStats[Stat.UncappedLightningDamageResistancePct] = uncappedLight;
        clientStats[Stat.UncappedChaosDamageResistancePct] = uncappedChaos;
        var orderedClientStats = clientStats.OrderBy(static p => p.Key).Select(static p => (p.Key, p.Value)).ToArray();

        var localGear = ItemModStats.Sum(equipped, Program.Items.Mods, local: true);
        // The local stat sum filters display values on modifiers that grant enemy auras.
        var helmet = equipment.FirstOrDefault(slot => slot.Row == PlayerInventories.Helmet).Item?.Item;
        var bodyArmour = equipment.FirstOrDefault(slot => slot.Row == PlayerInventories.BodyArmour).Item?.Item;
        int HelmetAura(uint stat) => helmet is null ? 0 : ItemModStats.ModifierStatValue(helmet, Program.Items.Mods, stat);
        var (helmetEnemyAuras, hasGarbNoCritAura) = ReadAllyEquipmentEnemyAuras(helmet, bodyArmour, Program.Items.Mods);
        var equipmentAuras = new List<PlayerMinions.Aura>(ItemDamageAuras(localGear));
        if (helmet is not null)
        {
            var tyrantDamage = new Dictionary<uint, int>();
            EmptySocketPools.ApplyItemSocketScaling([helmet], Program.Items.Mods, tyrantDamage);
            if (tyrantDamage.Count > 0)
                equipmentAuras.Add(new(AuraCatalog.TyrantCrownAlly, 0, 60,
                    [.. tyrantDamage.Select(stat => (stat.Key, stat.Value))])
                {
                    SharesWithAllies = true,
                    AffectsSource = false,
                    RadiusIncludesSourceArea = true,
                    IsItemAura = true,
                });
            var helmetStats = ItemModStats.Sum([helmet], Program.Items.Mods);
            int PerHundred(uint statKey, int attribute) =>
                ActorScale.Saturate((long)helmetStats.GetValueOrDefault(statKey) * (attribute / 100));
            int tribBlock = PerHundred(Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength, stats.GetValueOrDefault(Stat.Strength));
            int tribCrit = PerHundred(Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity, stats.GetValueOrDefault(Stat.Dexterity));
            int tribCast = PerHundred(Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence, stats.GetValueOrDefault(Stat.Intelligence));
            if (tribBlock != 0 || tribCrit != 0 || tribCast != 0)
                equipmentAuras.Add(new(AuraCatalog.TribunalAlly, 0, 60,
                    [(Stat.AdditionalBlockPct, tribBlock), (Stat.BaseCriticalStrikeMultiplierPlus, tribCrit),
                     (Stat.BaseCastSpeedPlusPct, tribCast)])
                {
                    SharesWithAllies = true,
                    AffectsSource = false,
                    RadiusIncludesSourceArea = true,
                    IsItemAura = true,
                });
        }
        var kingmaker = ReadKingmaker(equipped, Program.Items.Mods);
        var wornGrants = WornGrantedSkillOwner(player).For(equipment);
        return new ComputedStats(new([], [], modEffects) { ShrineBuffRows = shrine.ShrineBuffRows }, stats, maxLife, maxEs, uniqueCount, orderedClientStats)
        {
            Feast = wornGrants.Where(grant => grant.EffectId == FeastOfFleshEffect)
                .Select(grant => (WornGrantedSkills.Grant?)grant).FirstOrDefault(),
            WatchedWearer = watchedWearer,
            AppliedWearer = wearer & watchedWearer,
            WatchedEvents = events,
            AppliedEvents = recent,
            Watched = watched,
            Applied = nearby & watched,
            ChargeSnapshot = watchCharges ? charges : null,
            Weapons = weapons,
            EquipmentAuras = [.. equipmentAuras],
            TyrantResistance = HelmetAura(Stat.LocalDisplayNearbyEnemiesAllResistancesPct),
            EyeResistance = HelmetAura(Stat.LocalDisplayFireAndColdResistDebuff),
            HelmetEnemyAuras = helmetEnemyAuras,
            HasGarbNoCritAura = hasGarbNoCritAura,
            SquirmingTerrorWorms = squirmingTerrorWorms,
            UncappedFireResistance = uncappedFire,
            MaxFireResistance = maxFire,
            AvatarHosts = stats.GetValueOrDefault(Stat.AvatarOfFireRotationActive) > 0
                ? [.. equipment.Select(slot => slot.Item).Where(item => ItemModStats.ModifierStatValue(item.Item, Program.Items.Mods,
                    Stat.AvatarOfFireRotationActive) > 0).Select(item => item.Id).Order()] : [],
            Consecrate = wornGrants.Where(IsConsecrateGrant)
                .Select(grant => (WornGrantedSkills.Grant?)grant).FirstOrDefault(),
            MaxWard = maxWard,
            MaxMana = maxMana,
            HasActionSpeedFloorAura = hasActionSpeedFloorAura,
            HasPerquilsToeAura = hasPerquilsToeAura,
            KingmakerAura = (kingmaker.Fortify, kingmaker.Culling, kingmaker.CritMulti, kingmaker.Iir, kingmaker.Radius),
        };
    }

    // Cerberus Limb grants flat stats based on the shield alone, before character and encounter scaling.
    static void AddShieldConversions(Dictionary<uint, int> stats, int armour, int evasion, int energyShield)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        void Add(uint key, long value)
        {
            if (value != 0) stats[key] = ActorScale.Saturate(Get(key) + value);
        }
        var bonus = DynamicScalingStats.ShieldConversionBonuses(armour, energyShield, Get);
        Add(Stat.BasePhysicalDamageReductionRating, (long)(evasion / 5) * Get(Stat.PhysicalDamageReductionRatingPer5EvasionOnShield));
        Add(Stat.BaseEvasionRating, bonus.Evasion);
        Add(Stat.BaseMaximumEnergyShield, bonus.EnergyShield);
    }

    static (int Armour, int Evasion, int EnergyShield, int Block) ArmourDefences(Item item, ItemCatalog.BaseType bt)
    {
        var (armour, evasion, energyShield) = Program.Items.Defences(bt) is { } defs
            ? ItemDefences.Calculate(item, defs, Program.Items.Mods)
            : (0, 0, 0);
        int block = ItemModStats.ShieldBlock(Program.Items, item, bt);
        return (armour, evasion, energyShield, block);
    }
}
