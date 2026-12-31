
public static partial class Game
{
    internal static long StationaryWalkToken(Player player)
    {
        double now = AreaTime(player), rest = player.Walk.ArrivesAt;
        double fullSeconds = Math.Max(0, Math.Floor(now - rest));
        return (long)Math.Min(50, fullSeconds);
    }

    static int RepeatSpellAreaIncrease(Func<uint, int> get, int repeat, bool finalRepeat) => repeat <= 0 ? 0
        : ActorScale.Saturate((long)repeat * get(SkillArea.IncreasedPerRepeat)
            + (finalRepeat ? get(Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct) : 0));

    static IReadOnlyDictionary<uint, int> WithRepeatSpellArea(Player player, ushort skill, int effect,
        IReadOnlyDictionary<uint, int> own, int repeat)
    {
        if (repeat <= 0) return own;
        int Get(uint stat) => ActorScale.Saturate((long)own.GetValueOrDefault(stat)
            + (stat == Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct ? PlayerStat(player, stat) : 0));
        int area = RepeatSpellAreaIncrease(Get, repeat, repeat == SpellRepeats(player, skill, effect));
        return area == 0 ? own : new Dictionary<uint, int>(own)
        {
            [SkillArea.BaseIncreased] = ActorScale.Saturate((long)own.GetValueOrDefault(SkillArea.BaseIncreased) + area),
        };
    }

    // The player's final stats for a skill's area (SkillArea): the panel total skill_area_of_effect_+% already holds the
    // base_skill_area_of_effect_+% of passives, items, /god and /set_aoe (PanelStats), so the base form is left out
    // here and only a skill's own base (gem quality) goes in when the skill's stats are laid over. SkillArea.Increased
    // sums both forms; with the player's base still in, every area skill counted it twice.
    public static Dictionary<uint, int> AreaPlayerStats(Player player) =>
        SkillArea.WithoutPlayerBase(
            GameEvents.FinalStatsBuilding.Any
                ? FinalPlayerStats(player).ToDictionary(kv => kv.Item1, kv => kv.Item2)
                : new(CharacterPlayerStats(player)),
            SkillArea.BaseIncreased);

    // The stats every player skill's area reads: the player's stats without their base increased area (AreaPlayerStats,
    // or the snapshot a caller already holds with that base taken out the same way), the skill's own stats laid over, and
    // the increased area scoped to the skill's types (SkillArea.TypedIncrease) added to skill_area_of_effect_+%. Every
    // player skill's area goes through here, so no caller merges the player's base form a second time. Totem, trap and
    // mine come from the supported stats (is_totem, is_trap, is_remote_mine), so a support that makes one counts.
    public static Dictionary<uint, int> SkillAreaStats(Player player, IReadOnlyDictionary<uint, int> own, int effect,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var stats = playerStats is null ? AreaPlayerStats(player)
            : SkillArea.WithoutPlayerBase(new(playerStats), SkillArea.BaseIncreased);
        MergeSkillStatsInto(stats.GetValueOrDefault, (key, value) => stats[key] = value, own);
        ResolveSkillAreaStats(player, own, effect, stats, stats.GetValueOrDefault,
            (key, value) => stats[key] = value, key => stats.Remove(key));
        return stats;
    }

    // Read-only overlay for callers that only query area stats (SkillRadius) without copying the full player stat map.
    static AreaStatOverlay SkillAreaStatOverlay(Player player, IReadOnlyDictionary<uint, int> own, int effect,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        IReadOnlyDictionary<uint, int> baseStats = playerStats
            ?? (GameEvents.FinalStatsBuilding.Any ? AreaPlayerStats(player) : CharacterPlayerStats(player));
        var overlay = new AreaStatOverlay(baseStats, own.Count + 8);
        MergeSkillStatsInto(overlay.GetValueOrDefault, overlay.Set, own);
        ResolveSkillAreaStats(player, own, effect, overlay, overlay.GetValueOrDefault, overlay.Set, overlay.Remove);
        return overlay;
    }

    sealed class AreaStatOverlay(IReadOnlyDictionary<uint, int> baseStats, int capacity)
        : IReadOnlyDictionary<uint, int>
    {
        readonly Dictionary<uint, int> written = new(capacity);
        HashSet<uint>? removed;

        public void Set(uint key, int value) { removed?.Remove(key); written[key] = value; }
        public void Remove(uint key) { written.Remove(key); (removed ??= []).Add(key); }

        public int GetValueOrDefault(uint key) => TryGetValue(key, out int value) ? value : 0;
        public bool TryGetValue(uint key, out int value)
        {
            if (written.TryGetValue(key, out value)) return true;
            if (key == SkillArea.BaseIncreased || (removed is not null && removed.Contains(key)))
            {
                value = 0;
                return false;
            }
            return baseStats.TryGetValue(key, out value);
        }

        public bool ContainsKey(uint key) => TryGetValue(key, out _);
        public int this[uint key] => TryGetValue(key, out int value) ? value : throw new KeyNotFoundException();

        IEnumerable<KeyValuePair<uint, int>> Entries()
        {
            foreach (var kv in written) yield return kv;
            foreach (var kv in baseStats)
                if (kv.Key != SkillArea.BaseIncreased && !written.ContainsKey(kv.Key)
                    && (removed is null || !removed.Contains(kv.Key)))
                    yield return kv;
        }

        public IEnumerable<uint> Keys => Entries().Select(kv => kv.Key);
        public IEnumerable<int> Values => Entries().Select(kv => kv.Value);
        public int Count => Entries().Count();
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() => Entries().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // The same area projection over a skill's dependency-tracked stat map, reading the player's base stats without
    // copying them (GemSkills).
    internal static SkillStatMap SkillAreaStatsTracked(Player player, IReadOnlyDictionary<uint, int> own, int effect,
        IReadOnlyDictionary<uint, int> playerStats, SkillStatTracker tracker)
    {
        var stats = new SkillStatMap(playerStats, tracker);
        stats.Remove(SkillArea.BaseIncreased);
        MergeSkillStatsInto(stats.GetValueOrDefault, stats.Set, own);
        ResolveSkillAreaStats(player, own, effect, stats, stats.GetValueOrDefault, stats.Set, key => stats.Remove(key));
        return stats;
    }

    static void ResolveSkillAreaStats(Player player, IReadOnlyDictionary<uint, int> own, int effect,
        IReadOnlyDictionary<uint, int> stats, Func<uint, int> Get, Action<uint, int> set, Action<uint> remove)
    {
        var skills = SkillsFor(player);
        bool known = effect >= 0;
        var types = new SkillArea.Types(known && skills.IsMelee(effect), known && skills.IsAttack(effect),
            known && skills.IsWarcry(effect), known && skills.IsVaal(effect),
            Get(Stat.IsTotem) != 0, Get(Stat.IsTrap) != 0, Get(Stat.IsRemoteMine) != 0)
        {
            Bow = known && skills.HasType(effect, "Bow"),
        };
        if (Get(Stat.GladiatorAreaOfEffectPlusPctFinalWhileWieldingMace) != 0
            && !WeaponProfileFor(player, activeSet: true).Mace
            && ActiveMainHand(player)?.Type?.Class != "Sceptre" && ActiveOffHand(player)?.Type?.Class != "Sceptre")
            remove(Stat.GladiatorAreaOfEffectPlusPctFinalWhileWieldingMace);
        int typed = SkillArea.TypedIncrease(Get, types);
        if (known && skills.IsSpell(effect) && skills.IsNova(effect)
            && Get(Stat.LocalRingNovaSpellsAreaOfEffectPlusPctFinal) is not 0 and var ringNova)
        {
            const uint more = Stat.SkillAreaOfEffectPlusPctFinalFromSkillSpecificStat;
            set(more, ActorScale.Saturate(Math.Max(0L, 100L + Get(more)) * Math.Max(0L, 100L + ringNova) / 100 - 100));
        }
        if (types.Attack && Get(Stat.UniqueAttacksHaveAreaPlusPctWhileInMainHand) != 0 && ActiveMainHand(player) is { } main)
            typed = ActorScale.Saturate((long)typed + PlainItemSum(main.Item, ItemsFor(player).Mods)
                .GetValueOrDefault(Stat.UniqueAttacksHaveAreaPlusPctWhileInMainHand));
        if (Get(Stat.RetaliationSkillAreaOfEffectPlusPct) is int retaliationArea and not 0 && known && skills.IsRetaliation(effect))
            typed = ActorScale.Saturate((long)typed + retaliationArea);
        if (known && skills.EffectId(effect) is { } id)
        {
            if (Get(Stat.ChaosSkillsAreaOfEffectPlusPct) is int chaosArea and not 0 && skills.HasType(effect, "Chaos"))
                typed = ActorScale.Saturate((long)typed + chaosArea);
            if (IsHeraldAura(id)) typed += Get(Stat.AreaOfEffectPlusPctWithHeraldSkills);
            if (id == "InfernalCry") typed += Get(Stat.InfernalCryAreaOfEffectPlusPct);
            if (IsBlightChannel(id) || id == VaalBlightEffect) typed += Get(Stat.BlightRadiusPlusPct);
            if (IsDischarge(id) && Get(Stat.DischargeAreaOfEffectPlusPctFinal) is int dischargeArea and not 0)
            {
                const uint more = Stat.SkillAreaOfEffectPlusPctFinalFromSkillSpecificStat;
                set(more, ActorScale.Saturate(Math.Max(0L, 100L + Get(more))
                    * Math.Max(0L, 100L + dischargeArea) / 100 - 100));
            }
            if (IsGalvanicArrow(id))
            {
                typed += Get(Stat.ShrapnelShotRadiusPlusPct);
                if (Get(Stat.AdditiveArrowSpeedModifiersApplyToAreaOfEffect) != 0)
                    typed += Get(Stat.ProjectileSpeedPlusPct)
                        + own.GetValueOrDefault(Stat.BaseProjectileSpeedPlusPct)
                        + Get(Stat.GalvanicArrowProjectileSpeedPlusPct);
            }
        }
        if (Get(Stat.AreaOfEffectPlusPctWhileWieldingBow) is int bow and not 0 && WeaponFor(player).Bow)
            typed += bow;
        if (Get(Stat.TwoHandedMeleeAreaOfEffectPlusPct) is int twoHandedArea and not 0
            && WeaponProfileFor(player, activeSet: true).TwoHandMelee)
            typed = ActorScale.Saturate((long)typed + twoHandedArea);
        if (Get(Stat.SkillAreaOfEffectWhenUnarmedPlusPct) is int unarmedArea and not 0
            && WeaponProfileFor(player, activeSet: true).Unarmed)
            typed = ActorScale.Saturate((long)typed + unarmedArea);
        if (Get(Stat.AoePlusPctPerSecondWhileStationaryUpTo50) is int stationaryRate and > 0)
        {
            StatGraph.ReadInput((int)StatInput.Walk);
            SkillDynamic.Record(SkillDynamicKey.StationaryWalk, StationaryWalkToken(player));
            double now = AreaTime(player), rest = player.Walk.ArrivesAt;
            double fullSeconds = Math.Max(0, Math.Floor(now - rest));
            int increase = (int)Math.Min(50, fullSeconds * stationaryRate);
            if (increase < 50) StatsChangeIn(rest + fullSeconds + 1 - now);
            typed = ActorScale.Saturate((long)typed + increase);
        }
        if (Get(Stat.CycloneAreaOfEffectPlusPctPerAdditionalMeleeRange) is int perRange and > 0)
        {
            int additional = Math.Max(0, CycloneAdditionalMeleeRange(player, effect, own));
            if (additional > 0)
            {
                int bonus = ActorScale.Saturate((long)additional * perRange);
                set(Stat.VirtualCycloneSkillAreaOfEffectPlusPctFromMeleeRange, bonus);
                typed = ActorScale.Saturate((long)typed + bonus);
            }
        }
        if (player.PlayerLife == 0 && Get(Stat.AreaOfEffectPlusPctWhileDead) is int deadArea and not 0)
            typed = ActorScale.Saturate((long)typed + deadArea);
        typed = ActorScale.Saturate((long)typed + LightRadiusAreaOfEffectBonusPct(player, stats));
        if (typed != 0)
            set(SkillArea.Increase, Get(SkillArea.Increase) + typed);
        if (Get(Stat.StygianSpireTotemAreaOfEffectPlusPctFinalPerMaximumTotem) is int totemMore and not 0)
            set(Stat.StygianSpireTotemAreaOfEffectPlusPctFinalPerMaximumTotem, types.Totem
                ? ActorScale.Saturate((long)totemMore * TotemAllowance(player, effect, own, stats)) : 0);
    }

    static int CycloneAdditionalMeleeRange(Player player, int effect, IReadOnlyDictionary<uint, int> own)
    {
        var weapon = WeaponFor(player);
        if (!weapon.Melee) return 0;
        int Additional(SkillCatalog.Unarmed w) =>
            MeleeSkillReach(player, w, effect, own) - w.Range + (w.LocalSources?.GetValueOrDefault(Stat.LocalWeaponRangePlus) ?? 0);
        int main = Additional(weapon);
        if (OffhandWeaponFor(player) is { Melee: true } off)
            return (main + Additional(off)) / 2;
        return main;
    }

    static IReadOnlyDictionary<uint, int> WithIncreasedSkillArea(IReadOnlyDictionary<uint, int> own, int increased) =>
        increased == 0 ? own : new Dictionary<uint, int>(own)
        {
            [SkillArea.BaseIncreased] = ActorScale.Saturate((long)own.GetValueOrDefault(SkillArea.BaseIncreased) + increased),
        };

    // A player skill's radius in cells from baseRadius (its own active_skill_base_radius_+ added), through SkillAreaStats.
    public static int SkillRadius(Player player, int baseRadius, IReadOnlyDictionary<uint, int> own, bool spell, int effect,
        IReadOnlyDictionary<uint, int>? playerStats = null) =>
        SkillArea.Radius(baseRadius, SkillAreaStatOverlay(player, own, effect, playerStats).GetValueOrDefault, spell);

    // Non-player actors (mercenaries, minions) keep base_skill_area_of_effect_+% directly in caster stats and must not
    // inherit the player's weapons, stationary walk timer, death bonuses, or light radius.
    public static Dictionary<uint, int> NonPlayerSkillAreaStats(Player player, IReadOnlyDictionary<uint, int> own, int effect,
        IReadOnlyDictionary<uint, int> caster)
    {
        var stats = MergeSkillStats(caster, own);
        int Get(uint key) => stats.GetValueOrDefault(key);
        var skills = SkillsFor(player);
        bool known = effect >= 0;
        var types = new SkillArea.Types(known && skills.IsMelee(effect), known && skills.IsAttack(effect),
            known && skills.IsWarcry(effect), known && skills.IsVaal(effect),
            Get(Stat.IsTotem) != 0, Get(Stat.IsTrap) != 0, Get(Stat.IsRemoteMine) != 0)
        {
            Bow = known && skills.HasType(effect, "Bow"),
        };
        int typed = SkillArea.TypedIncrease(Get, types);
        if (Get(Stat.RetaliationSkillAreaOfEffectPlusPct) is int retaliationArea and not 0 && known && skills.IsRetaliation(effect))
            typed = ActorScale.Saturate((long)typed + retaliationArea);
        if (known && skills.HasType(effect, "Chaos") && Get(Stat.ChaosSkillsAreaOfEffectPlusPct) is int chaosArea and not 0)
            typed = ActorScale.Saturate((long)typed + chaosArea);
        if (typed != 0)
            stats[SkillArea.Increase] = ActorScale.Saturate((long)stats.GetValueOrDefault(SkillArea.Increase) + typed);
        return stats;
    }

    public static int NonPlayerSkillRadius(Player player, int baseRadius, IReadOnlyDictionary<uint, int> own, bool spell, int effect,
        IReadOnlyDictionary<uint, int> caster)
    {
        var stats = NonPlayerSkillAreaStats(player, own, effect, caster);
        return SkillArea.Radius(baseRadius, key => stats.GetValueOrDefault(key), spell);
    }
}
