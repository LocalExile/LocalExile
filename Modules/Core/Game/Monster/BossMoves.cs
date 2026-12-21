using System.Collections.Concurrent;
using System.Text.RegularExpressions;

/// <summary>
/// The moves of a unique monster's kit the skill types do not mark as a travel: a boss's own teleport (Merveil's, a
/// "…Teleport" or "…Blink" skill) and a monster-only movement skill (ActiveSkillType Movement without Travel: a warp,
/// a flicker, a monster leap). MonsterSkills.ShapeOf plays them as a travel: the action toward the player, the monster
/// where it lands, its hit around that if it deals damage. Without them a boss whose kit is one ranged spell stood at
/// its spawn point for the whole fight (Merveil, the Siren).
/// </summary>
public static partial class BossMoves
{
    internal const int HydraBarrageEffect = 6039;
    // Steps of a scripted encounter, not something to do in a fight (a teleport of the player, a trip to the arena's
    // centre, a start or portal-in, a hide), and the ids BossKits.Effects leaves out for what they drive.
    static readonly string[] Scripted =
    [
        "TeleportPlayer", "ToCentre", "NoTeleport", "TeleportTower", "StartFight", "PortalIn", "Hide", "Detonation",
        "MirrorArrow", "Burrow", "TeleportMarker", "DeathTeleport",
        "Daemon", "MemoryGame", "Bond", "Mark", "Souls", "EmptyAction", "Emerge", "Retreat",
        "Cyclone", "Impact", "Trigger", "Flee", "InAoE", "OutAoE",
    ];

    static readonly ConcurrentDictionary<int, (bool Move, bool Teleport)> Kinds = new();

    static (bool Move, bool Teleport) KindOf(SkillCatalog catalog, int effect) => Kinds.GetOrAdd(effect, e =>
    {
        string id = catalog.EffectId(e) ?? "";
        if (id.Length == 0 || id.EndsWith("GA", StringComparison.Ordinal) || id.EndsWith("EG", StringComparison.Ordinal)
            || Scripted.Any(w => id.Contains(w, StringComparison.Ordinal))) return (false, false);
        // A move the monster makes itself: not a hold (Cyclone), a clone (Blink Arrow), a mine, or a skill set off for it.
        if (catalog.IsChannelled(e) || catalog.HasType(e, "Minion") || catalog.CastsOnDeath(e) || catalog.IsAura(e)
            || catalog.HasType(e, "Triggered") || catalog.HasType(e, "RemoteMined")) return (false, false);
        bool projectile = catalog.IsProjectile(e) || id.Contains("Projectile", StringComparison.Ordinal) || id.Contains("Shot", StringComparison.Ordinal);
        if ((id.Contains("Teleport", StringComparison.Ordinal) || id.EndsWith("Blink", StringComparison.Ordinal)) && !projectile) return (true, true);
        return (!projectile && catalog.IsMovement(e), false);
    });

    /// <summary>Skills that fire several projectiles one after another from one cast, and how far apart (seconds). The
    /// tables give one projectile a cast; the barrage is the official server's script (wiki: Merveil's "barrage of ice
    /// bolts"), so the numbers are ours.</summary>
    public static readonly Dictionary<string, (int Count, double Seconds)> Barrages = new(StringComparer.Ordinal)
    {
        ["MerveilIceSpear"] = (4, .18),
        // The Maven's Cascade of Pain: the cannon cast (11740 MavenEASCannon, clip cannon_01) fires five sequential
        // piercing cold projectiles (wiki: "fires 5 sequential balls of ice that pierce all targets"; 11749).
        ["MavenEASCannon"] = (5, .14),
        ["MavenCannonColdProjectile"] = (5, .14),
        // The Nucleus' Ball Lightning: five sequential slow balls (11727).
        ["MavenBrainProjectileBlast"] = (5, .25),
        // Small barrage (11729) — the wiki gives no count; the server's old BrainSmallShot used 6 and keeps it.
        ["MavenBrainSmallProjectileBarrage"] = (6, .15),
        // Large barrage (11728), the five big slow lightning balls: five shots 0.8 s apart, each re-aimed.
        ["MavenBrainLargeProjectileBarrage"] = (5, .60),
        // Decelerating Projectiles: three (wiki; 11752..11754, number_of_projectiles_override 1 each).
        ["MavenBrainDeceleratingProjectile"] = (3, .30),
    };

    /// <summary>The extra casts of a projectile spell: the client's spell action plays again and releases at the same contact
    /// (11-skills.md, Spell repeats). A channelled skill has none.</summary>
    public static int ShotRepeats(SkillCatalog catalog, int effect, int level)
    {
        if (!catalog.IsSpell(effect) || catalog.IsAttack(effect) || catalog.IsChannelled(effect) || !catalog.IsProjectile(effect)) return 0;
        var stats = Game.GolemData.Skill(catalog, effect, level).Stats;
        return stats.GetValueOrDefault(Stat.DisableSkillRepeats) != 0 ? 0
            : Math.Clamp(stats.GetValueOrDefault(Stat.BaseSpellRepeatCount) + stats.GetValueOrDefault(Stat.SkillRepeatCount), 0, 255);
    }

    /// <summary>The extra casts of a spell that lands as an area, a contact or a marker. Flameblast uses its count as stages;
    /// channelled spells and totems' summons have none.</summary>
    public static int AreaRepeats(SkillCatalog catalog, int effect, Func<uint, int> get) =>
        !catalog.IsSpell(effect) || catalog.IsAttack(effect) || catalog.IsChannelled(effect) || catalog.IsProjectile(effect)
            || SkillCatalog.ActionTypeId(effect) is not { } type || type is "ChargedBlast" || type != "Arc" && !catalog.IsArea(effect)
            || get(Stat.DisableSkillRepeats) != 0 ? 0
            : Math.Clamp(get(Stat.BaseSpellRepeatCount) + get(Stat.SkillRepeatCount), 0, 255);

    /// <summary>The barrage a skill fires, or null for a single shot. A repeated spell's shots are one cast
    /// (<paramref name="seconds"/>) apart.</summary>
    public static (int Count, double Seconds)? BarrageOf(SkillCatalog catalog, int effect, int level, double seconds,
        int? countOverride = null)
    {
        if (ShotRepeats(catalog, effect, level) is > 0 and var repeats)
            return (countOverride ?? 1 + repeats, Math.Max(.033, seconds));
        return catalog.EffectId(effect) is { } id && Barrages.TryGetValue(id, out var barrage) && barrage.Count > 1
            ? (countOverride ?? barrage.Count, barrage.Seconds) : null;
    }

    /// <summary>The barrage with a per-cast count override, without a change to the shared skill profile.</summary>
    public static (int Count, double Seconds)? BarrageOf(SkillCatalog catalog, int effect, int? countOverride)
    {
        if (effect == 2361
            && catalog.EffectStats(effect, 1).FirstOrDefault(s => s.Item1 == Stat.SkillRepeatCount).Item2 is > 0 and var repeats)
            return (countOverride ?? 1 + Math.Min(repeats, 255), Math.Max(.033, catalog.CastTimeMs(effect) / 1000d));
        return catalog.EffectId(effect) is { } id && Barrages.TryGetValue(id, out var barrage) && barrage.Count > 1
            ? (countOverride ?? barrage.Count, barrage.Seconds) : null;
    }

    /// <summary>The barrage a skill fires, or null for a single shot (kept for compiled callers).</summary>
    public static (int Count, double Seconds)? BarrageOf(SkillCatalog catalog, int effect)
    {
        if (effect == 2361
            && catalog.EffectStats(effect, 1).FirstOrDefault(s => s.Item1 == Stat.SkillRepeatCount).Item2 is > 0 and var repeats)
            return (1 + Math.Min(repeats, 255), Math.Max(.033, catalog.CastTimeMs(effect) / 1000d));
        return catalog.EffectId(effect) is { } id && Barrages.TryGetValue(id, out var barrage) && barrage.Count > 1 ? barrage : null;
    }

    static readonly ConcurrentDictionary<int, bool> SequentialBarrages = new();

    public static bool IsSequentialBarrage(SkillCatalog catalog, int effect) =>
        effect == HydraBarrageEffect || (effect >= 0 && SequentialBarrages.GetOrAdd(effect, static (row, skills) =>
            skills.EffectStats(row, 1).Any(s => s.Item1 == Stat.ProjectilesBarrage && s.Item2 != 0), catalog));

    public static bool IsBarrage(SkillCatalog catalog, int effect, int level) =>
        IsSequentialBarrage(catalog, effect) || BarrageOf(catalog, effect, level, 1) is not null;

    /// <summary>Kept for compiled callers.</summary>
    public static bool IsBarrage(SkillCatalog catalog, int effect) =>
        IsSequentialBarrage(catalog, effect) || BarrageOf(catalog, effect) is not null;

    public const int GreustSpearBarrageEffect = 5623;
    public const int ForemanGroundSlamEffect = 6038;

    // The twelve spear-throw events of attack_barrage_01 in the Greust rig, in milliseconds.
    internal static readonly IReadOnlyList<int> GreustSpearThrowTimes = [997, 1197, 1399, 1598, 1832, 2032,
        2231, 2431, 2630, 2832, 3031, 3231];

    /// <summary>A boss skill that raises a hazard under the player which strikes a moment later: the art, the wait, the
    /// radius it hits within, the stat that says how many come up (0: one) and how far around the first the others
    /// scatter (cells). The object and its timing are the official server's; the client has only the art
    /// (MiscObjects MerveilGeyser), so every number is ours.</summary>
    /// <param name="Count">How many come up when the skill's CountStat is 0 or absent.</param>
    /// <param name="Pulse">While it stays (the skill's base_skill_effect_duration, else StaySeconds) it strikes again
    /// this often (seconds).</param>
    /// <param name="Cooldown">The least cooldown the kit gives it: a field of them is not raised every turn.</param>
    public sealed record StrikeRow(string Art, double Seconds, double Radius, uint CountStat, int Count, double Spread,
        double StaySeconds, double Pulse, double Cooldown);

    public static readonly Dictionary<string, StrikeRow> Strikes = new(StringComparer.Ordinal)
    {
        // Brutus, Lord Incarcerator's spiked ground: his own spike art, one strike under the aim and the rest on
        // rings (StrikeRings below), 16 cells of area. The art, delay and impact time come from the kit skill.
        ["BrutusSpikedGround"] = new(
            "Metadata/Effects/Spells/monsters_effects/act1/brute/spikes/spike.ao", 0.15, 16, 0, 49, 0, 0, 0, 0),
        // One under the player and a few around; ten across the arena.
        ["MerveilGeyser"] = new(GeyserArt, 1.0, 6, 0, 4, 22, 10, 1, 4),
        ["MerveilMultiGeyser"] = new(GeyserArt, 1.2, 6, Stat.MerveilNumberOfGeysers, 10, 55, 6, 1, 9),
    };

    const string GeyserArt = "Metadata/Effects/Spells/monsters_effects/act1/merveil/water_geyser/watertest.ao";

    /// <summary>The delayed strike a kit skill places instead of a plain hit, or null.</summary>
    public static (MonsterDelayedStrike Strike, double Radius, int Count, double Spread, int Pulses, double Pulse, double Cooldown)? StrikeOf(
        SkillCatalog catalog, int effect, byte level)
    {
        if (catalog.EffectId(effect) is not { } id || !Strikes.TryGetValue(id, out var row)) return null;
        var stats = Game.GolemData.Skill(catalog, effect, level).Stats;
        int count = row.CountStat != 0 && stats.GetValueOrDefault(row.CountStat) is > 0 and var named ? Math.Min(named, 30) : Math.Max(1, row.Count);
        double stay = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var ms ? ms / 1000d : row.StaySeconds;
        int pulses = row.Pulse > 0 ? (int)Math.Floor(Math.Max(0, stay - row.Seconds) / row.Pulse) : 0;
        double impactSeconds = Math.Max(0.1, stay - row.Seconds);
        string? markerArt = RingsOf(id) is not null ? null : row.Art;
        return (new(row.Seconds, markerArt, row.Art, impactSeconds, false), row.Radius, count, row.Spread, pulses, row.Pulse, row.Cooldown);
    }

    /// <summary>Where the other hazards of one use come up: scattered within <paramref name="spread"/> cells of the
    /// first, on walkable ground outside barriers.</summary>
    public static List<(int X, int Y)> StrikeSpots((int X, int Y) at, int count, double spread, Random random,
        AreaLayout layout, IReadOnlySet<(int X, int Y)>? barrier = null)
    {
        List<(int X, int Y)> spots = [];
        for (int tries = 0; spots.Count < count && tries < count * 6; tries++)
        {
            // Evenly over the disc, not bunched at its centre.
            double turn = random.NextDouble() * Math.Tau, far = Math.Max(6, spread * Math.Sqrt(random.NextDouble()));
            var spot = (at.X + (int)Math.Round(Math.Cos(turn) * far), at.Y + (int)Math.Round(Math.Sin(turn) * far));
            if (layout.WalkableFor(spot.Item1, spot.Item2, 0) && (barrier is null || !barrier.Contains(spot))) spots.Add(spot);
        }
        return spots;
    }

    /// <summary>A teleport or a monster-only movement skill a kit plays as a travel.</summary>
    public static bool IsMove(SkillCatalog catalog, int effect) => KindOf(catalog, effect).Move;

    /// <summary>A teleport: the kit gives it a longer cooldown when the tables give none.</summary>
    public static bool IsTeleport(SkillCatalog catalog, int effect) => KindOf(catalog, effect).Teleport;

    /// <summary>The cooldown a kit gives a move the tables give none (seconds, ours): a boss that teleports every free
    /// turn only blinks around the player and never casts.</summary>
    public const double TeleportCooldown = 8, MoveCooldown = 6;
    /// <summary>Strike layouts that fill even rings around the aim instead of scattering, by GrantedEffects Id: each
    /// ring is a distance from the aim (cells) and how many spikes it holds.</summary>
    static readonly Dictionary<string, IReadOnlyList<(double Distance, int Count)>> StrikeRings =
        new(StringComparer.Ordinal)
    {
        // Brutus, Lord Incarcerator's spiked ground: three even rings, five cells apart, 8/16/24 spikes.
        ["BrutusSpikedGround"] = [(5, 8), (10, 16), (15, 24)],
    };

    /// <summary>The ring layout of a strike, or null when it scatters within its spread.</summary>
    public static IReadOnlyList<(double Distance, int Count)>? RingsOf(string? effectId) =>
        effectId is not null && StrikeRings.TryGetValue(effectId, out var rings) ? rings : null;

    /// <summary>The cells of even rings around the aim, unwalkable cells and barriers left out.</summary>
    public static List<(int X, int Y)> RingSpots((int X, int Y) at, IReadOnlyList<(double Distance, int Count)> rings,
        AreaLayout layout, IReadOnlySet<(int X, int Y)>? barrier = null) =>
        [.. RingCells(at, rings).Where(cell =>
            barrier?.Contains(cell) != true && layout.WalkableFor(cell.X, cell.Y, 1))];

    /// <summary>The cells of even rings around the aim, in ring order: each ring's spikes start at its top and go
    /// round.</summary>
    public static List<(int X, int Y)> RingCells((int X, int Y) at, IReadOnlyList<(double Distance, int Count)> rings)
    {
        var spots = new List<(int X, int Y)>();
        foreach (var (distance, count) in rings)
            for (int i = 0; i < count; i++)
            {
                double angle = i * (Math.Tau / count);
                spots.Add((at.X + (int)Math.Round(Math.Cos(angle) * distance),
                           at.Y + (int)Math.Round(Math.Sin(angle) * distance)));
            }
        return spots;
    }

}
