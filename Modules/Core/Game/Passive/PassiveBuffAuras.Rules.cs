using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using DamageConversion = GameServer.Core.World.DamageConversion;

public static partial class Game
{
    internal const string TricksterActionSpeedCapTemplate = "TricksterNearbyEnemyActionSpeedCap";
    internal const string OccultistNearbyChilledTemplate = "OccultistNearbyEnemiesChilled";
    internal const string ChampionNearbyTauntedTemplate = "ChampionNearbyEnemiesTaunted";

    // Standard Ascendancy enemy auras whose runtime consumers are implemented in EnemyDebuffs.Rules, MonsterMods,
    // BossKits, MonsterAilments, and Monsters.
    static readonly HashSet<string> StandardEnemyAuraTemplates =
    [
        "OccultistNearbyEnemiesColdChaosResistLifeRegen",
        "OccultistNearbyEnemiesColdChaosResistLifeRegenHardMode",
        "OccultistNearbyChilledEnemiesReducedHitDamage",
        OccultistNearbyChilledTemplate,
        "OccultistNearbyHinderedEnemiesReducedDotDamage",
        "AuguryOfPenitence",
        "AuguryOfPenitenceHardMode",
        "ScionAuguryOfPenitence",
        "ScionAuguryOfPenitenceHardMode",
        TricksterActionSpeedCapTemplate,
        "NearbyEnemiesHaveReducedCooldownRecovery",
        "AscedancyEnemyPhysicalDamageConvertedToFire",
        "CustomAscendancyEnemyPhysicalDamageConvertedToFire",
        ChampionNearbyTauntedTemplate,
    ];

    // The inflicter supplies the conversion, even when the monster attacks a different party member or a minion.
    static void AddAilmentConversions(Dictionary<uint, int> stats, int fire, int cold, int lightning)
    {
        if (cold > 0)
        {
            const uint key = Stat.BasePhysicalDamagePctToConvertToCold;
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + cold);
        }
        if (fire > 0)
        {
            const uint key = Stat.BasePhysicalDamagePctToConvertToFire;
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + fire);
        }
        if (lightning > 0)
        {
            const uint key = Stat.BasePhysicalDamagePctToConvertToLightning;
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + lightning);
        }
    }

    // The conversion the player's passive enemy auras give this monster's hit when it stands within their radius of the
    // player at contact (an applied aura's base_physical_damage_%_to_convert_to_fire or Reliquarian Kaom's Binding's
    // base_from_enemy_physical_damage_%_to_convert_to_fire), by the player's own conversion rules
    // (DamageStats.Conversion); null when none applies. Shaper of Flames' "Enemies Ignited by you have 40% of Physical
    // Damage converted to Fire Damage" and the matching shock modifier follow the active applications.
    // Call in the area's frame.
    public static DamageConversion? EnemyAuraConversionLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now,
        Func<uint, int>? stat = null)
    {
        if (!m.Hostile || player.PlayerLife == 0) return null;
        var at = m.Walk.Position(now);
        var stats = new Dictionary<uint, int>();
        int passivePhysToFire = 0;
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. JewelAllocatedNodes(player), .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
            if (aura.Stats.Count > 0 && Dist(at, playerAt) <= aura.Radius)
                foreach (var (key, value) in aura.Stats)
                {
                    uint target = key == Stat.BaseFromEnemyPhysicalDamagePctToConvertToFire
                        ? Stat.BasePhysicalDamagePctToConvertToFire : key;
                    stats[target] = stats.GetValueOrDefault(target) + value;
                    if (target == Stat.BasePhysicalDamagePctToConvertToFire)
                        passivePhysToFire = ActorScale.Saturate((long)passivePhysToFire + value);
                }
        ApplyNearbyEnemyPhysicalToFire(stats, at, playerAt, stat, passivePhysToFire);
        int compKaom = CompanionNearbyEnemyPhysToFireLocked(player, at, now);
        if (compKaom > 0)
        {
            const uint key = Stat.BasePhysicalDamagePctToConvertToFire;
            int current = stats.GetValueOrDefault(key);
            if (compKaom > current) stats[key] = compKaom;
        }
        AddAilmentConversions(stats, m.Ignites.ActivePhysicalConversion(now), m.Effects[Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold],
            m.Ailments.ShockPhysicalConversion(now));
        var conversion = DamageStats.Conversion(stats, Stats, attack: true);
        return conversion.IsEmpty ? null : conversion;
    }

    /// <summary>Kaom's Binding on a living Mercenary (or peer's Mercenary) within 60 cells of an attacking hostile:
    /// returns the strongest <c>local_nearby_enemies_base_physical_damage_%_to_convert_to_fire</c> value.</summary>
    internal static int CompanionNearbyEnemyPhysToFireLocked(Player player, (int X, int Y) monsterAt, double now)
    {
        int best = 0;
        void Check(ActiveCompanion? comp)
        {
            if (comp is null || comp.Monster.Dead || comp.Monster.Life == 0) return;
            int pct = comp.Monster.Effects[Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire];
            if (pct > best && Dist(monsterAt, comp.Monster.Walk.Position(now)) <= DiscipleOfKitavaCorpseRadius)
                best = pct;
        }
        Check(player.Companion);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (peer.PlayerLife > 0) Check(peer.Companion);
        return best;
    }

    internal static int NearbyEnemyPhysToFireAuraLocked(Player player, (int X, int Y) monsterAt, double now)
    {
        int best = CompanionNearbyEnemyPhysToFireLocked(player, monsterAt, now);
        if (player.PlayerLife > 0 && Dist(monsterAt, player.Walk.Position(now)) <= DiscipleOfKitavaCorpseRadius)
            best = Math.Max(best, PlayerStatValues(player).GetValueOrDefault(Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire));
        return best;
    }

    // The sum of one stat of the player's passive enemy auras on this monster at contact, by the radius at that moment
    // (Overwhelm's base_critical_strike_multiplier_+ for its critical strikes on the player). Call in the area's frame.
    public static int EnemyAuraStatLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now, uint stat)
    {
        if (!m.Hostile || player.PlayerLife == 0 || !(stat is var key)) return 0;
        var at = m.Walk.Position(now);
        long sum = 0;
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. JewelAllocatedNodes(player), .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
            if (Dist(at, playerAt) <= aura.Radius)
                foreach (var (s, value) in aura.Stats) if (s == key) sum += value;
        return (int)Math.Clamp(sum, int.MinValue, int.MaxValue);
    }

    // Strongest (most negative) non-stacking reduction for one stat across this monster's applied passive enemy auras
    // (m.Effects from EnemyDebuffsTick) and this player's live aura radius at contact.
    static int EnemyAuraReductionLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now, uint stat)
    {
        int value = Math.Min(0, m.Effects[stat]);
        if (!m.Hostile || player.PlayerLife == 0) return value;
        var at = m.Walk.Position(now);
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. JewelAllocatedNodes(player), .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
            if (Dist(at, playerAt) <= aura.Radius)
                foreach (var (s, v) in aura.Stats) if (s == stat && v < value) value = v;
        return value;
    }

    /// <summary>Occultist Frigid Wake: nearby chilled enemies deal 10% reduced damage with hits.</summary>
    public static double EnemyAuraHitDamageFactorLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now)
    {
        if (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) <= 0) return 1;
        int pct = EnemyAuraReductionLocked(player, m, playerAt, now, Stat.HitDamagePlusPctWhileChilled);
        return pct == 0 ? 1 : Math.Max(0, 1 + pct / 100.0);
    }

    /// <summary>Inquisitor Augury of Penitence: nearby enemies deal 8% less elemental damage.</summary>
    public static double EnemyAuraElementalDamageFactorLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now)
    {
        int pct = EnemyAuraReductionLocked(player, m, playerAt, now, Stat.InquisitorAuraElementalDamagePlusPctFinal);
        return pct == 0 ? 1 : Math.Max(0, 1 + pct / 100.0);
    }

    /// <summary>Occultist Withering Presence: nearby hindered enemies deal 15% reduced damage over time.</summary>
    public static double EnemyAuraDotDamageFactorLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now)
    {
        if (!IsMonsterHindered(player.Area, m, now)) return 1;
        int pct = EnemyAuraReductionLocked(player, m, playerAt, now, Stat.DamageOverTimePlusPctWhileHindered);
        return pct == 0 ? 1 : Math.Max(0, 1 + pct / 100.0);
    }

    public static bool IsMonsterHindered(GameArea area, SpawnedMonster target, double at) =>
        target.HinderedUntil > at || target.TotemHinderedUntil > at || target.AbyssalHinderedUntil > at
        || target.Effects[Stat.IsHindered] != 0 || SpiderHinder(target, at) > 0 || StormbindHinder(area, target, at) > 0
        || WitherHinder(target, at) > 0 || BlightHinder(target, at).Slow > 0
        || VoidSphereHinder(area, target, at) > 0 || TornadoHinder(area, target, at) > 0;

    // Whether the server applies this enemy aura: Overwhelm, blind, standard Ascendancy enemy auras, or a module's own.
    public static bool EnemyAuraActs(PassiveBuffAuras.Aura aura) => aura.Enemies && aura.Radius > 0
        && (PassiveBuffAuras.AppliedByName(aura) || StandardEnemyAuraTemplates.Contains(aura.Template));
}
