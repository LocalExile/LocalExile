using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // "Curse Enemies with <Hex> on Hit" (the influenced glove and ring suffixes): the stat's value is the level of the curse
    // gem it applies, through the same owner a cast curse uses (curse limit, hexproof).
    static readonly (uint Stat, string Effect)[] ItemCurseOnHitStats =
    [
        (Stat.CurseOnHitLevelDespair, "Despair"), (Stat.CurseOnHitLevelElementalWeakness, "ElementalWeakness"),
        (Stat.CurseOnHitLevelFlammability, "Flammability"), (Stat.CurseOnHitLevelFrostbite, "Frostbite"),
        (Stat.CurseOnHitLevelConductivity, "Conductivity"), (Stat.CurseOnHitLevelVulnerability, "Vulnerability"),
    ];

    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(string Effect, int Level), IReadOnlyDictionary<uint, int>>>
        ItemCurseOnHitGemStats = new();

    /// <summary>Whether a curse (a hex, not a mark) is running on the monster: "against Cursed Enemies".</summary>
    public static bool CursedNow(SpawnedMonster m, double now) =>
        m.ExistingCurses?.HasActive(now, includeMarks: false) == true;

    static readonly string[] RandomCurseHexes = [.. CurseCatalog.All.Where(p => !p.Value.Mark).Select(p => p.Key).Order(StringComparer.Ordinal)];

    /// <summary>The hex an action names, or one of all hexes for "random".</summary>
    internal static string HexNamed(string? curse, Random random) =>
        curse == "random" ? RandomCurseHexes[random.Next(RandomCurseHexes.Length)] : curse ?? "";

    /// <summary>A hit curses its monster with a hex at a gem level, as a cast of it would (curse limit, hexproof): what
    /// "Curse Enemies with X on Hit" does, and the effect rules' "curse". <paramref name="resend"/>: a hit within this
    /// many seconds of the last application leaves the running curse alone (0: every hit applies it again).</summary>
    internal static void CurseOnHitLocked(Player player, SpawnedMonster target, string effect, int level,
        IReadOnlyDictionary<uint, int> hitStats, double now, double resend, bool ignoreCurseLimit = false, int addedEffect = 0)
    {
        if (level <= 0 || target.Dead || target.Life == 0 || player.Reservations.Secondary) return;
        if (resend > 0 && addedEffect == 0 && target.Curses.FindApplication(player.Id, effect, ignoreCurseLimit) is { } held && now < held.Until && now - held.Applied < resend) return;
        var curse = ItemCurseOnHitGemStats.GetValue(SkillsFor(player), static _ => new()).GetOrAdd((effect, level),
            static IReadOnlyDictionary<uint, int> (key, catalog) => catalog.EffectRow(key.Effect) is int row and >= 0
                ? catalog.EffectStats(row, key.Level).ToDictionary(p => p.Item1, p => p.Item2) : new Dictionary<uint, int>(),
            SkillsFor(player));
        if (curse.Count != 0) ApplyCurseDataLocked(player, target, 0, effect, curse, now, false, hitStats,
            addedEffect: addedEffect, ignoresLimit: ignoreCurseLimit);
    }

    // In the area's frame, with the other on-hit curses. Each qualifying hit reapplies the hex for its full duration.
    internal static void ItemCursesOnHitLocked(Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> hitStats,
        double now, bool mayTriggerMark = true, Random? random = null)
    {
        TryItemEnfeebleOnHitLocked(player, target, hitStats, now, random ?? AreaRng(player));
        ItemHexesOnHitLocked(player, target, hitStats, now);
        ApplyUniqueCurseOnHitPctLocked(player, target, hitStats, now, random);
        if (mayTriggerMark && !ItemEffectRules.Enabled)
            TryTriggeredAssassinsMarkLocked(player, target, hitStats.GetValueOrDefault(Stat.CurseOnHitLevelAssassinsMark),
                now, hitStats, "AssassinsMarkTriggered");
    }

    static void TryItemEnfeebleOnHitLocked(Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> hitStats,
        double now, Random random, uint? casterId = null)
    {
        if (target.HasCurses && target.Curses.HasActive(now)) return;
        int chance = hitStats.GetValueOrDefault(Stat.CurseWithEnfeebleOnHitPctAgainstUncursedEnemies);
        if (!GameServer.Core.World.RandomRolls.Chance(chance, 100, random)) return;
        const string effect = "Enfeeble";
        var stats = ItemCurseStats(SkillsFor(player), effect, 1);
        if (stats.Count != 0)
            ApplyCurseDataLocked(player, target, 0, effect, stats, now, false, hitStats, casterId: casterId);
    }


    static void ItemCursesOnBlockLocked(Player player, SpawnedMonster attacker, double now,
        IReadOnlyDictionary<uint, int> stats, bool spell, bool projectile, bool melee)
    {
        if (player.PlayerLife == 0 || attacker is not { Hostile: true, Dead: false, Life: > 0 }) return;
        if (stats.GetValueOrDefault(Stat.CurseOnBlockLevel5Vulnerability) != 0)
            ApplyItemCurseLocked(player, attacker, "Vulnerability", 5, now, stats);
        (uint stat, string effect) = spell ? (Stat.CurseOnSpellBlockLevel15ElementalWeakness, "ElementalWeakness")
            : projectile ? (Stat.CurseOnProjectileBlockLevel15TemporalChains, "TemporalChains")
            : melee ? (Stat.CurseOnMeleeBlockLevel15Punishment, "Punishment") : (0u, "");
        if (stat != 0 && stats.GetValueOrDefault(stat) > 0)
            ApplyItemCurseLocked(player, attacker, effect, 15, now, stats, ignoresLimit: true);
        if (stats.GetValueOrDefault(Stat.CurseOnBlockPctChanceFlammabilityWithPlus20PctEffect) is > 0 and var chance
            && RandomRolls.Chance(chance, 100, AreaRng(player)))
            ApplyItemCurseLocked(player, attacker, "Flammability", 15, now, stats, addedEffect: 20);
    }

    static void RandomHexWhenHitLocked(Player player, SpawnedMonster attacker, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.RandomCurseWhenHitPctIgnoringCurseLimit);
        if (chance <= 0 || player.PlayerLife == 0 || attacker is not { Hostile: true, Dead: false, Life: > 0 }) return;
        var random = AreaRng(player);
        if (RandomRolls.Chance(chance, 100, random))
            CurseOnHitLocked(player, attacker, HexNamed("random", random), 1, stats, now, resend: 0, ignoreCurseLimit: true);
    }

    readonly record struct SocketedHitHex(ushort Skill, SupportedGem Gem, int Chance);

    static SocketedHitHex[] CaptureSocketedHitHexes(Player player, ActiveSkillSet? active)
    {
        List<SocketedHitHex>? hexes = null;
        var skills = SkillsFor(player);
        var gems = active is null ? GemSkillEffects(player) : active.Gems;
        foreach (var (id, effect, _, _, _, gemId) in gems)
        {
            if (gemId == 0 || !CurseCatalog.Hex(skills.EffectId(effect))) continue;
            var gem = BaseSupportedSkill(player, id);
            int chance = gem.Stats.GetValueOrDefault(Stat.UniqueCurseEnemiesWithSocketedCurseOnHitPctChance);
            if (gem.RequirementsMet && chance > 0 && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1)
                (hexes ??= []).Add(new(id, gem, chance));
        }
        return hexes?.ToArray() ?? [];
    }

    static readonly RuleTable<SkillBuildScope, SocketedHitHex[]> ScopedHitHexes = new();

    static SocketedHitHex[] SocketedHitHexes(Player player)
    {
        if (CurrentActiveSkills(player) is { } active)
            return active.HitHexes ??= CaptureSocketedHitHexes(player, active);
        if (BuildScopeOf(player) is not { Building: false } scope) return CaptureSocketedHitHexes(player, null);
        scope.CheckGemInputs(ItemsOf(player), InactiveItems.GetValueOrDefault(CharacterName(player)));
        return ScopedHitHexes.GetValue(scope, static s => CaptureSocketedHitHexes(s.Player, null));
    }

    static void ApplySocketedHitHexesLocked(Player player, SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int> hitStats, Random random, SocketedHitHex[]? capturedHitHexes = null)
    {
        // Mark of Submission's own support carries the Hex's chance. Cache the compatible sockets, including
        // the empty result, for the lifetime of the current active skills.
        var hexes = capturedHitHexes ?? SocketedHitHexes(player);
        foreach (var hex in hexes)
            if (RandomRolls.Chance(hex.Chance, 100, random))
                ApplyCurseLocked(player, target, hex.Skill, now, false, hex.Gem, hitStats, 0, 1,
                    endTrigger: DoomBlastForCastLocked(player, hex.Gem));
    }

    internal static void ItemHexesOnHitLocked(Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> stats,
        double now, uint? casterId = null)
    {
        foreach (var (stat, effect) in ItemCurseOnHitStats)
        {
            int level = stats.GetValueOrDefault(stat);
            if (level <= 0) continue;
            var curse = ItemCurseStats(SkillsFor(player), effect, level);
            if (curse.Count != 0) ApplyCurseDataLocked(player, target, 0, effect, curse, now, false, stats, casterId: casterId);
        }
    }

    static void TryDeathmarkedLocked(Player player, SpawnedMonster target, double now, IReadOnlyDictionary<uint, int> stats) =>
        TryTriggeredAssassinsMarkLocked(player, target,
            stats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXAssassinsMarkWhenYouCriticallyHitRareOrUniqueEnemyWithAttacks),
            now, stats, "AssassinsMarkTriggeredAssassin");

    static void TryTriggeredAssassinsMarkLocked(Player player, SpawnedMonster target, int level, double now,
        IReadOnlyDictionary<uint, int> stats, string sourceEffect)
    {
        if (level <= 0 || !MayPaySkillCost(player)
            || target is not { Hostile: true, Dead: false, Life: > 0, Rarity: MonsterRarity.Rare or MonsterRarity.Unique }
            || ActiveMarkTarget(player, now) is not null) return;
        var skills = SkillsFor(player);
        int row = skills.EffectRow(sourceEffect);
        if (row < 0 || now < player.SkillReadyAt.GetValueOrDefault(row)
            || GemDisabled(player, row) is not null) return;
        var own = ItemCurseStats(skills, sourceEffect, level);
        if (own.Count == 0) return;
        var triggered = new SupportedGem(row, level, 0, [], own, Granted: true);
        var caster = FinalPlayerStats(player).ToDictionary(p => p.Item1, p => p.Item2);
        var paying = MergeSkillStats(caster, own, skills.IsChannelled(row), SkillCostMore(player, own),
            SkillCostScopeFor(skills, triggered));
        if (!SkillCostLocked(player, row, own, paying, out uint mana, out int life, out uint shield,
                out uint fromShield, out int rage)
            || !PayResolvedSkillCostLocked(player, paying, mana, life, shield, fromShield, rage,
                null, out uint manaPaid, out uint lifePaid)
            || !SettleSkillPaymentLocked(player, row, manaPaid, (long)manaPaid + lifePaid + shield + fromShield + rage, paying))
            return;
        int cooldown = skills.CooldownMs(row, level);
        if (cooldown > 0)
        {
            double rate = TriggerRecoveryRate(player, caster,
                (long)own.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct) +
                own.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct));
            player.SkillReadyAt[row] = now + cooldown / 1000d / rate;
        }
        if (lifePaid > 0)
        {
            CorruptingFeverOnLifeSpentLocked(player, lifePaid, null, now);
            PresentStats(player);
        }
        if (lifePaid > 0 || manaPaid > 0)
        {
            player.Frames.Area?.Life.Resend(player);
            if (player.ProjectileRuntime is { Active: true } session)
                session.Enqueue(() => SendSkillCost(player, lifePaid, "Triggered Assassin's Mark cost"));
        }
        ApplyCurseDataLocked(player, target, 0, "AssassinsMark", own, now, false, stats);
    }

    static void ApplyItemCurseLocked(Player player, SpawnedMonster target, string effect, int level, double now,
        IReadOnlyDictionary<uint, int> stats, bool ignoresLimit = false, int addedEffect = 0, uint? casterId = null)
    {
        if (level <= 0) return;
        if (target.HasCurses && target.Curses.FindApplication(casterId ?? player.Id, effect, ignoresLimit) is { } held
            && addedEffect == 0 && now < held.Until && now - held.Applied < 1) return;
        var curse = ItemCurseStats(SkillsFor(player), effect, level);
        if (curse.Count != 0) ApplyCurseDataLocked(player, target, 0, effect, curse, now, false, stats, addedEffect: addedEffect, casterId: casterId, ignoresLimit: ignoresLimit);
    }

    static IReadOnlyDictionary<uint, int> ItemCurseStats(SkillCatalog skills, string effect, int level) =>
        ItemCurseOnHitGemStats.GetValue(skills, static _ => new()).GetOrAdd((effect, level),
            static IReadOnlyDictionary<uint, int> (key, catalog) => catalog.EffectRow(key.Effect) is int row and >= 0
                ? catalog.EffectStats(row, key.Level).ToDictionary(p => p.Item1, p => p.Item2) : new Dictionary<uint, int>(), skills);
}
