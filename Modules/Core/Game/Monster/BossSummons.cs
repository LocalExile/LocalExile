using System.Collections.Concurrent;
using GameServer.Core.Projectiles;
using System.Text.RegularExpressions;
using static Game;

/// <summary>
/// The monsters a boss's summon skill brings when the client's tables do not say. A summon skill names its monster
/// through its stat set (Game.MonsterSummonOf), but some bosses' summons carry no such stat: which monster comes is in
/// the official server's AI scripts, which the client does not have. Those were left out of the kit (Piety never
/// called her blood elementals, Daresso his clones).
/// <para>Such a summon takes a monster of the boss's own family (its metadata folder) whose id or name holds the word
/// the skill summons ("SummonBloodElementals": a "BloodElemental"), or none. It then works as any other monster summon
/// does: cast time, cooldown, the cap of living summons, hostile, no experience or items.</para>
/// </summary>
public static partial class BossSummons
{
    internal const int SummonEyeEffect = 5139;
    internal const int DwellerSummonEffect = 12107;
    internal const int ViperSnakes = 3690;

    // MiscAnimated 3219, caustic_impact.ao: EffectDrivenEvent gives delays in seconds and local positions.
    internal static readonly (double Delay, ContactPoint Offset)[] SnakeSpawns =
    [
        (.142, new(70.231f, -58.656f, 0)),
        (.144, new(-90.976f, 0, 0)),
        (.150, new(74.123f, 80.961f, 0)),
    ];

    static readonly ConcurrentDictionary<(int Boss, int Effect, long CooldownVersion), SkillCatalog.MonsterSummonInfo?> Cache = new();

    /// <summary>The summon for a boss's skill whose tables name no monster, or null for a skill that summons nothing
    /// (or nothing the server can create).</summary>
    public static SkillCatalog.MonsterSummonInfo? For(SkillCatalog catalog, MonsterCatalog.Variety boss, int effect)
    {
        var info = Cache.GetOrAdd((boss.Row, effect, SkillCatalog.CooldownHookRevision), _ => Resolve(catalog, boss, effect));
        // A guessed summon takes the count the caller last set (a test or a runtime override): the cached row was
        // built with the count at its first resolution, and an explicit row names its own count, so only a guessed
        // one is re-counted here.
        return info is { } && !HasOverride(effect) ? info with { Count = Count } : info;
    }

    static readonly string[] Skipped = ["EmptyAction", "Portal", "Cage", "Double", "Fragment", "Lieutenant"];

    /// <summary>How many monsters a guessed summon brings (ours: the tables give no number).</summary>
    public static int Count = 2;

    /// <summary>The summon rows the guess cannot name, and what they raise: the row's monster and how many at a time.
    /// A guess looks in the boss's own folder and then for a name the skill's last word starts; these rows name
    /// nothing it can find. Atziri's demons are skeletons from another folder, her mirrors are a skill with no summon
    /// word at all, Piety's eye spawners carry no summon word, and Shavronne's books name no monster. Every variety
    /// here is one the blob can serialize: a summon the catalog cannot create is a skill that silently does nothing.</summary>
    static readonly Dictionary<int, (string Variety, int Count)> Overrides = new()
    {
        [ViperSnakes] = ("Metadata/Monsters/LegionLeague/LegionVaalSparkSnake", SnakeSpawns.Length),
        [3386] = ("Metadata/Monsters/Skeletons/SkeletonMeleeKnightElementalSwordAtziri", 3), // AtziriSummonDemons
        [3401] = ("Metadata/Monsters/Atziri/AtziriMirror", 2),                               // AtziriMirrorImage
        [3402] = ("Metadata/Monsters/Atziri/AtziriMirror2", 2),                              // AtziriMirrorImageUber
        [4962] = ("Metadata/Monsters/Parasite/ChieftainParasiteBoss", 8),                    // ChieftainParasiteSummonParasites
        [SummonEyeEffect] = ("Metadata/Monsters/Eyes/EyeSpawned", 1),                      // Eye Hatchery
        [5243] = ("Metadata/Monsters/EyeSpawner/EyeSpawnerEmergePiety", 1),                  // PietyActivateEyeSpawner
        [5244] = ("Metadata/Monsters/Eyes/EyePiety", 1),                                     // PietyActivateEyeSpawner2
        [6246] = ("Metadata/Monsters/AnimatedItem/AnimatedArmourTreasureGolem", 1),           // SummonGoldAnimatedArmour
        [6674] = ("Metadata/Monsters/Totems/ShavronneTowerLightningBook", 2),                 // ShavronneSummonLightningBooks
        [6675] = ("Metadata/Monsters/Totems/ShavronneTowerLightningBook", 2),                 // ShavronneSummonLightningBooksOnTarget
        [DwellerSummonEffect] = ("Metadata/Monsters/SandSpitters/SandSpitterColdDwellerMinion", 2),
    };

    internal const int IntiBloodProjectile = 2629;

    /// <summary>The smaller copy Inti of the Blood Moon's blood projectile leaves where it ends
    /// (kiweth_projectile_spawn_kiweth). The tables name no monster and no number: taking the Vassal of Inti is ours
    /// (by its name), and so is how many may stand at once: four, a small pack, since each throws its own blood balls
    /// in a low-level side area. Not an override: the cast stays a projectile attack.</summary>
    internal static SkillCatalog.MonsterSummonInfo? IntiVassal() =>
        Game.Monsters.Find("Metadata/Monsters/Kiweth/KiwethBossMinion") is { Supported: true } vassal
            ? new(vassal.Row, 1, 0, NoRewards: true, 0, 0) { Limit = 4, DiesWithParent = true,
                DiesWhenParentDeleted = true }
            : null;

    /// <summary>Where the copy goes: where the ball ends, or the first cell back towards where it was thrown from that
    /// its body fits on, so a ball stopped by a thin wall does not leave it on the far side.</summary>
    internal static (int X, int Y) IntiVassalSpot(Player player, int variety, ProjectileVector from, (int X, int Y) end)
    {
        int size = Math.Max(0, (Game.Monsters.Find(variety)?.ObjectSize ?? 1) - 1);
        double dx = from.X - end.X, dy = from.Y - end.Y;
        int steps = (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy));
        for (int i = 0; i <= steps; i++)
        {
            double back = steps == 0 ? 0 : i / (double)steps;
            (int X, int Y) cell = ((int)Math.Round(end.X + dx * back), (int)Math.Round(end.Y + dy * back));
            if (player.Layout.WalkableFor(cell.X, cell.Y, size) && !player.Barrier.Contains(cell)) return cell;
        }
        return end;
    }

    /// <summary>Whether the row has an explicit summon override (<see cref="Overrides"/>).</summary>
    public static bool HasOverride(int effect) => Overrides.ContainsKey(effect);

    static SkillCatalog.MonsterSummonInfo? Resolve(SkillCatalog catalog, MonsterCatalog.Variety boss, int effect)
    {
        if (Overrides.TryGetValue(effect, out var over))
        {
            // An override names its monster outright: the guess cannot find it, and the variety may not move (Atziri's
            // mirrors stand where they rise) or may live in another folder (her demons are skeletons).
            if (Game.Monsters.Find(over.Variety) is not { Supported: true } target || target.Row == boss.Row) return null;
            double castTime = catalog.CastTimeMs(effect) / 1000d;
            double cool = catalog.CooldownMs(effect, 1) / 1000d;
            return new(target.Row, over.Count, 65, NoRewards: true, castTime > 0 ? castTime : 1, cool > 0 ? cool : 14)
            {
                DiesWithParent = true,
            };
        }
        string? id = catalog.EffectId(effect);
        if (id is null || !SummonWord().IsMatch(id) || id.Contains("Statue", StringComparison.Ordinal)) return null;
        // Not a step of an encounter or a skill that drives another object (a portal, a cage, a double of the player).
        if (Skipped.Any(w => id.Contains(w, StringComparison.Ordinal))) return null;
        string? monster = Guess(boss, id);
        if (monster is null || Game.Monsters.Find(monster) is not { Supported: true } variety || variety.Row == boss.Row) return null;
        double cast = catalog.CastTimeMs(effect) / 1000d;
        double cooldown = catalog.CooldownMs(effect, 1) / 1000d;
        return new(variety.Row, Count, 65, NoRewards: true, cast > 0 ? cast : 1, cooldown > 0 ? cooldown : 14)
        {
            DiesWithParent = true,
        };
    }

    [GeneratedRegex("Summon|Revive|Raise|SpawnMinion|CallMinion", RegexOptions.CultureInvariant)]
    private static partial Regex SummonWord();

    /// <summary>A monster of the boss's family the skill's last word names: for "AtziriSummonDemons" one whose id or name
    /// holds "Demon", in the boss's folder.</summary>
    static string? Guess(MonsterCatalog.Variety boss, string skill)
    {
        int slash = boss.Id.LastIndexOf('/');
        if (slash < 0) return null;
        string folder = boss.Id[..(slash + 1)];
        var words = Regex.Matches(skill, "[A-Z][a-z]+").Select(m => m.Value).ToList();
        int at = words.FindLastIndex(w => w is "Summon" or "Revive" or "Raise" or "Spawn" or "Call");
        if (at < 0) return null;
        var rest = words.Skip(at + 1).Where(w => w.Length > 2).ToList();
        if (rest.Count == 0) return null;
        // The whole name first ("BloodElementals": a BloodElemental), in the family and then anywhere; then any one word
        // of it, in the family only (one word anywhere would match half the game).
        string joined = Singular(string.Concat(rest));
        // A word that names no kind of monster finds whichever one holds it.
        if (joined is "Minion" or "Friend" or "Monster" or "Ally" or "Help" or "Add") return null;
        // Never a helper object (a daemon, an invisible marker, a [DNT] row), a map or standalone copy of a boss, or
        // the boss itself under another row (Konley summoning Konley); its own clones are fine when the row says so.
        bool Candidate(MonsterCatalog.Variety v) => v.Row != boss.Row && !v.BossHealthBar && v.MovementSpeed > 0 && v.Supported
            && !v.Id.Contains("Boss", StringComparison.Ordinal) && !v.Id.Contains("Standalone", StringComparison.Ordinal)
            && !v.Id.Contains("Daemon", StringComparison.Ordinal) && !v.Id.Contains("Invisible", StringComparison.Ordinal)
            && !v.Id.Contains("Raise", StringComparison.Ordinal) && !v.Id.Contains("Summon", StringComparison.Ordinal)
            && !v.Id.Contains("Chief", StringComparison.Ordinal)
            && (!v.Id.Contains("Clone", StringComparison.Ordinal) || skill.Contains("Clone", StringComparison.Ordinal))
            && !v.Name.Contains("DNT", StringComparison.Ordinal) && !v.Name.Contains("Daemon", StringComparison.Ordinal)
            && v.Name != "Invisible" && (v.Name != boss.Name || v.Id.Contains("Clone", StringComparison.Ordinal))
            // A named monster ("Kalria, The Risen", Soulmourn) is an encounter of its own, not a summon.
            && (!v.Name.Contains(',') || v.Name == boss.Name) && !BossKits.IsCampaignBoss(v) && !Named(v);
        bool Holds(MonsterCatalog.Variety v, string w) => v.Id.Contains(w, StringComparison.OrdinalIgnoreCase)
            || v.Name.Replace(" ", "").Contains(w, StringComparison.OrdinalIgnoreCase);
        var family = Game.Monsters.All.Where(v => v.Id.StartsWith(folder, StringComparison.Ordinal) && Candidate(v)).ToList();
        if (family.FirstOrDefault(v => Holds(v, joined)) is { } exact) return exact.Id;
        // Anywhere, only a monster whose own name starts with the whole word ("BloodElemental/BloodElemental"), so
        // "Skeletons" finds no "RhoaSkeleton".
        if (joined.Length >= 6 && Game.Monsters.All.Where(v => Candidate(v)
                && v.Id[(v.Id.LastIndexOf('/') + 1)..].StartsWith(joined, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => v.Id.Length).FirstOrDefault() is { } anywhere) return anywhere.Id;
        return null;
    }

    // A unique monster's row: the rarity-locked mods the tables give named monsters.
    static bool Named(MonsterCatalog.Variety v) => v.Id.Contains("Unique", StringComparison.Ordinal) || v.Name.StartsWith("The ", StringComparison.Ordinal);

    static string Singular(string word) =>
        word.EndsWith("ies", StringComparison.Ordinal) ? word[..^3] + "y"
        : word.EndsWith("s", StringComparison.Ordinal) && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1] : word;
}
