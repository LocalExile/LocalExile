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

    // The conversion the player's passive enemy auras give this monster's hit when it stands within their radius of the
    // player at contact (an applied aura's base_physical_damage_%_to_convert_to_fire or Reliquarian Kaom's Binding's
    // base_from_enemy_physical_damage_%_to_convert_to_fire), by the player's own conversion rules
    // (DamageStats.Conversion); null when none applies. Shaper of Flames' "Enemies Ignited by you have 40% of Physical
    // Damage converted to Fire Damage" joins it while the monster still carries an ignite from that source.
    // Call in the area's frame.
    public static DamageConversion? EnemyAuraConversionLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now,
        Func<uint, int>? stat = null)
    {
        if (!m.Hostile || player.PlayerLife == 0) return null;
        var at = m.Walk.Position(now);
        var stats = new Dictionary<uint, int>();
        int passivePhysToFire = 0;
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
            if (aura.Stats.Count > 0 && Dist(at, playerAt) <= aura.Radius)
                foreach (var (key, value) in aura.Stats)
                {
                    uint target = key == Stat.BaseFromEnemyPhysicalDamagePctToConvertToFire
                        ? Stat.BasePhysicalDamagePctToConvertToFire : key;
                    stats[target] = stats.GetValueOrDefault(target) + value;
                    if (target == Stat.BasePhysicalDamagePctToConvertToFire)
                        passivePhysToFire = ActorScale.Saturate((long)passivePhysToFire + value);
                }
        const int nearbyRadius = 30;
        const uint nearbyFire = Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire;
        int beltConversion = 0, shockConversion = 0;
        AddItemConversions(player, playerAt);
        foreach (var peer in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (peer.PlayerLife > 0 && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, player.Area))
                AddItemConversions(peer, peer.Walk.Position(now));

        int ignited = m.Ignites.ActivePhysicalConversion(now);
        int ownIgniteConversion = stat?.Invoke(Stat.EnemiesIgnitedByYouHavePhysicalDamagePctConvertedToFire) ?? 0;
        if (ownIgniteConversion > ignited && m.Ignites.HasActiveIgniteFrom(player.Id, now))
            ignited = ownIgniteConversion;
        if (ignited > 0 || beltConversion > 0)
        {
            const uint fire = Stat.BasePhysicalDamagePctToConvertToFire;
            stats[fire] = ActorScale.Saturate((long)stats.GetValueOrDefault(fire) + ignited + beltConversion);
        }
        if (shockConversion > 0)
        {
            const uint lightning = Stat.BasePhysicalDamagePctToConvertToLightning;
            stats[lightning] = ActorScale.Saturate((long)stats.GetValueOrDefault(lightning) + shockConversion);
        }
        var conversion = DamageStats.Conversion(stats, Stats, attack: true);
        return conversion.IsEmpty ? null : conversion;

        void AddItemConversions(Player owner, (int X, int Y) position)
        {
            bool isDefender = ReferenceEquals(owner, player);
            int Read(uint key) => isDefender && stat is not null ? stat(key) : PlayerStat(owner, key);

            if (Dist(at, position) <= nearbyRadius)
            {
                int nearby = Read(nearbyFire);
                if (isDefender) nearby -= Math.Max(0, passivePhysToFire);
                beltConversion = Math.Max(beltConversion, nearby);
            }
            if (m.Ailments.HasShockFrom(owner.Id, now))
                shockConversion = Math.Max(shockConversion,
                    Read(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning));
        }
    }

    // The sum of one stat of the player's passive enemy auras on this monster at contact, by the radius at that moment
    // (Overwhelm's base_critical_strike_multiplier_+ for its critical strikes on the player). Call in the area's frame.
    public static int EnemyAuraStatLocked(Player player, SpawnedMonster m, (int X, int Y) playerAt, double now, uint stat)
    {
        if (!m.Hostile || player.PlayerLife == 0 || !(stat is var key)) return 0;
        var at = m.Walk.Position(now);
        long sum = 0;
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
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
        foreach (var aura in PassiveBuffAuras.EnemyAurasFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. AnointPassives.GrantedFor(player), .. ForbiddenPassives.GrantedArrayFor(player)], LeagueFor(player).HardMode, EnemyAuraActs))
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
        target.HinderedUntil > at || target.TotemHinderedUntil > at
        || target.Effects[Stat.IsHindered] != 0 || SpiderHinder(target, at) > 0 || StormbindHinder(area, target, at) > 0
        || VariableHinder(target, at) > 0 || BlightHinder(target, at).Slow > 0
        || VoidSphereHinder(area, target, at) > 0 || TornadoHinder(area, target, at) > 0;

    // Whether the server applies this enemy aura: Overwhelm, blind, standard Ascendancy enemy auras, or a module's own.
    public static bool EnemyAuraActs(PassiveBuffAuras.Aura aura) => aura.Enemies && aura.Radius > 0
        && (PassiveBuffAuras.AppliedByName(aura) || StandardEnemyAuraTemplates.Contains(aura.Template));
}
