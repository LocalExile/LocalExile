using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

/// <summary>
/// The daemons a box's mods name (Mods.MonsterMetadata, <c>Metadata/Monsters/Daemon/ChestDaemon*</c>, the Strange Barrel's
/// and Weylam's): each is a "use skill once" daemon whose GrantedEffects are its skills. The summoning ones bring their
/// monsters as guards, in waves: a skill's <c>number_of_monsters_to_summon</c> (or packs), at its
/// <c>summoned_monster_rarity</c>, once and then <c>skill_repeat_count</c> more times, a cast time apart (the monster is
/// its SummonedSpecificMonsters row's, through <see cref="SkillCatalog.MonsterSummon"/>). The spell daemons are
/// StrongboxDaemonSpells.cs.
/// </summary>
public static partial class MapStrongboxes
{
    /// <summary>How long each daemon lives, in frames (1/30 s) after the click: the middle of the lifetimes recorded in the
    /// official game (the plain summoning daemon 31 to 106 frames over 10 boxes; the others 1 to 3 boxes each). The
    /// daemons the recordings never show live as the plain one does.</summary>
    static readonly Dictionary<string, int> DaemonFrames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ChestDaemonSummonNormal"] = 45, ["ChestDaemonFreeze"] = 4, ["ChestDaemonReviveAllWithOnslaught"] = 21,
        ["ChestDaemonExplode"] = 59, ["ChestDaemonDetonateDead"] = 78, ["ChestDaemonSummonSkeletons"] = 35,
        ["ChestDaemonSummonMagic"] = 141, ["ChestDaemonSummonRare"] = 67, ["ChestDaemonSummonExile"] = 68,
        ["ChestDaemonFirestorm"] = 99, ["ChestDaemonRandomCurse"] = 16, ["ChestDaemonPoison"] = 77, ["WeylamsWarchest"] = 305,
    };

    /// <summary>The frame after the click at which a box's items drop: one frame after its last daemon is gone (10 of 10
    /// recorded drops), the daemons being the box's mods' MonsterMetadata.</summary>
    public static int DropFrames(IEnumerable<string> daemons) =>
        1 + daemons.Select(d => DaemonFrames.GetValueOrDefault(d[(d.LastIndexOf('/') + 1)..], DaemonFrames["ChestDaemonSummonNormal"]))
            .DefaultIfEmpty(DaemonFrames["ChestDaemonSummonNormal"]).Max();

    /// <summary>A wave of guards that arrives at <paramref name="AtTicks"/> (UTC ticks).</summary>
    public sealed record Wave(long AtTicks, List<AreaPopulation.Spawn> Spawns)
    {
        public bool Weylam { get; init; }
    }

    static bool WeylamPirates(AreaPopulation.Spawn spawn) =>
        spawn.Pack is "WeylamsWarChestMagic" or "WeylamsWarChestRare" or "WeylamsWarChestUnique";

    /// <summary>The summon skills already covered by the guard mods or by the hazard daemon handler.</summary>
    static readonly HashSet<string> CoveredSummons = new(StringComparer.Ordinal)
    {
        "ChestSummonNormalMonsters", "ChestSummonMagicMonsters", "ChestSummonRareMonsters", "ChestSummonRareMonstersUniqueChest2",
        "ChestSummonRareMonstersUniqueChest3", "ChestSummonRareMonstersUniqueChest4", "ChestSummonFireWarband",
        "ChestSummonColdWarband", "ChestSummonLightningWarband", "ChestSummonChaosWarband", "ChestSummonAdditionalPack",
        // The Afarud packs (MapStrongboxes.AfarudPacks).
        "ChestSummonFaridunMonsters",
        // Hazards, not guards (StrongboxDaemonSpells.cs).
        "ChestSummonSandstormDaemon",
    };

    /// <summary>Summons whose SummonedSpecificMonsters row names no monster: the monsters of the same family stand in.
    /// OUR choice by name (the spiders' middle and large sizes for the barrel's magic and rare waves, the ghost pirates of
    /// Weylam's chest for its magic wave, the elemental Void Constructs for the Maelström Cell's waves).</summary>
    internal static readonly Dictionary<string, string[]> SummonStandIns = new(StringComparer.Ordinal)
    {
        // Ossified: its alternate_minion does not resolve to a skeleton (as for the shrine's summon); the skeleton its
        // ActiveSkill summon_skeletons raises stands in.
        ["ChestSummonSkeletons"] = ["Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStandard"],
        ["BarrelOfSpidersMagic"] = ["Metadata/Monsters/Spiders/SpiderBarrelOfSpidersMedium", "Metadata/Monsters/Spiders/SpiderBarrelOfSpidersMediumViperStrike",
            "Metadata/Monsters/Spiders/SpiderBarrelOfSpidersMediumFlickerStrike"],
        ["BarrelOfSpidersRare"] = ["Metadata/Monsters/Spiders/SpiderBarrelOfSpidersLarge", "Metadata/Monsters/Spiders/SpiderBarrelOfSpidersLargeViperStrike",
            "Metadata/Monsters/Spiders/SpiderBarrelOfSpidersLargeFlickerStriker"],
        ["WeylamsWarChestMagic"] = ["Metadata/Monsters/GhostPirates/GhostPirateBlackChest", "Metadata/Monsters/GhostPirates/GhostPirateBlackFlickerStrikeChest",
            "Metadata/Monsters/GhostPirates/GhostPirateBlackBowChest"],
        ["SummonKaomTotems"] = ["Metadata/Monsters/Totems/KaomsChestFlameTotem", "Metadata/Monsters/Totems/KaomsChestFirestormTotem",
            "Metadata/Monsters/Totems/KaomsChestFireballTotem", "Metadata/Monsters/Totems/KaomsChestFlameblastTotem"],
        ["UniqueDivStrongboxFire"] = ["Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceFire1",
            "Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceFire2"],
        ["UniqueDivStrongboxIce"] = ["Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceCold1",
            "Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceCold2"],
        ["UniqueDivStrongboxLightning"] = ["Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceLightning1",
            "Metadata/Monsters/ClockworkGolem/ClockworkGolemSpaceLightning2"],
    };
    static readonly Dictionary<string, string[]> SummonAliases = new(StringComparer.Ordinal)
    {
        ["BarrelOfSpidersMagic2"] = SummonStandIns["BarrelOfSpidersMagic"],
    };

    /// <summary>The daemons of the box's mods: each mod's MonsterMetadata variety, that variety's GrantedEffects ids,
    /// and whether the mod carries <c>chest_play_warning_sound</c> (telegraphed traps vs immediate on-activation traps).</summary>
    static List<(string Mod, string Daemon, string[] Skills, bool Warning)> Daemons(Player player, StrongboxCatalog.Definition type, Box box)
    {
        var result = new List<(string, string, string[], bool)>();
        var mods = ClientTables.TableOrEmpty("Mods");
        var varieties = ClientTables.TableOrEmpty("MonsterVarieties");
        var effects = ClientTables.TableOrEmpty("GrantedEffects");
        foreach (var line in StrongboxMods.Lines(ItemsFor(player).Mods, type, box.Explicits))
        {
            var mod = line.Mod;
            if (mods.Row(mod.Row) is not { } row || row.TextOrNull("MonsterMetadata") is not { Length: > 0 } daemon) continue;
            // Vaalsmithed Volcanic Fissure names a trigger daemon that has no skill; the skill is its "Use" daemon's.
            if (daemon == VaalFissureTriggerDaemon) daemon = VaalFissureUseDaemon;
            var variety = varieties.FirstOrDefault(v => v.Text("Id") == daemon);
            if (variety.Text("Id") != daemon) continue;
            bool warning = StrongboxMods.Value(line, "chest_play_warning_sound") > 0;
            result.Add((mod.Id, daemon, [.. variety.Ints("GrantedEffectsKeys").Select(e => effects.Row(e)?.Text("Id") ?? "").Where(e => e.Length > 0)], warning));
        }
        return result;
    }

    /// <summary>The waves of the box's summoning daemons, the first at <paramref name="now"/>.</summary>
    static List<Wave> SummonWaves(Player player, StrongboxCatalog.Definition type, Box box, DateTime now, Random random)
    {
        var waves = new List<Wave>();
        var skills = SkillsFor(player);
        int level = AreaLevel(player);
        int spot = 0;
        foreach (var (mod, daemon, effects, _) in Daemons(player, type, box))
        {
            const string warChestDaemon = "Metadata/Monsters/Daemon/WeylamsWarchest";
            bool weylam = daemon == warChestDaemon;
            int phase = 0;
            // shortcut: space slow clears across the recorded daemon lifetime until per-wave deadlines are recorded.
            double phaseSeconds = weylam ? DaemonFrames["WeylamsWarchest"] / (FramesPerSecond * Math.Max(1, effects.Length - 1)) : 0;
            foreach (string skill in effects)
            {
                int phaseIndex = phase++;
                if (CoveredSummons.Contains(skill)) continue;
                int row = skills.EffectRow(skill);
                if (row < 0) continue;
                var stats = skills.EffectStats(row, Math.Clamp(level, 1, 100)).ToDictionary(s => s.Item1, s => s.Item2);
                int Get(string name) => Stats.Key(name) is uint key ? stats.GetValueOrDefault(key) : 0;
                var pool = SummonPool(player, skill, skills.MonsterSummon(row, level)?.Variety, level, random);
                if (pool.Length == 0) continue;
                int count = Math.Max(1, Get("number_of_monsters_to_summon") + Get("number_of_melee_skeletons_to_summon"));
                int repeats = Get("skill_repeat_count");
                var rarity = (MonsterRarity)Math.Clamp(Get("summoned_monster_rarity"), 0, 3);
                double interval = Math.Max(0.25, skills.CastMs(row) / 1000.0 / Math.Max(0.05, 1 + Get("active_skill_cast_speed_+%_final") / 100.0));
                bool distinct = skill == "SummonKaomTotems";
                for (int wave = 0; wave <= repeats; wave++)
                {
                    var spawns = new List<AreaPopulation.Spawn>();
                    for (int i = 0; i < count; i++)
                    {
                        int variety = distinct ? pool[i % pool.Length] : pool[random.Next(pool.Length)];
                        double angle = spot++ * 2.399963229728653;
                        var (x, y) = player.Layout.Near((box.X + (int)Math.Round(Math.Cos(angle) * 7), box.Y + (int)Math.Round(Math.Sin(angle) * 7)));
                        spawns.Add(new(variety, x, y, rarity, skill));
                    }
                    var at = now.AddSeconds(phaseIndex * phaseSeconds + wave * interval);
                    waves.Add(new(at.Ticks, spawns) { Weylam = weylam });
                }
                Console.WriteLine($"[map-content] strongbox {box.Type} {mod}: {skill} {count} × {repeats + 1} {rarity} every {interval:0.##} s");
            }
        }
        return waves;
    }

    /// <summary>The mods a guard spawns with: <paramref name="area"/>'s, plus the more (or less) life of the summon
    /// skill that brings it (<see cref="AreaPopulation.Spawn.Pack"/>): its <c>active_skill_minion_life_+%_final</c>,
    /// applied as a monster's own summons apply it (MonsterSkills.FleshrendRaise). A pack that is no skill, or a skill
    /// without the stat, gets the area's alone.</summary>
    static MonsterModSet? GuardMods(Player player, string pack, MonsterModSet? area)
    {
        var skills = SkillsFor(player);
        int row = skills.EffectRow(pack);
        int life = row < 0 ? 0 : skills.EffectStats(row, Math.Clamp(AreaLevel(player), 1, 100))
            .FirstOrDefault(s => s.Item1 == Stat.ActiveSkillMinionLifePlusPctFinal).Item2;
        if (life == 0) return area;
        var mods = area ?? MonsterModSet.None;
        return mods with { Effects = mods.Effects.Plus(MonsterModCatalog.EncounterLifeStat, life) };
    }

    /// <summary>The monsters a summon skill may bring, as supported MonsterVarieties rows.</summary>
    static int[] SummonPool(Player player, string skill, int? variety, int level, Random random)
    {
        IEnumerable<int> rows;
        if (skill == "ChestSummonVaalSideAreaBoss")
            rows = ClientTables.TableOrEmpty("WorldAreas")
                .Where(r => r.Bool("IsVaalArea") && r.Text("Id") is { } id && id.StartsWith("MapSideArea", StringComparison.Ordinal))
                .SelectMany(r => r.Ints("Bosses_MonsterVarietiesKeys"));
        else if (variety is int v) rows = [v];
        else if (SummonStandIns.TryGetValue(skill, out var ids) || SummonAliases.TryGetValue(skill, out ids))
            rows = ids.Select(id => Monsters.Find(id)?.Row ?? -1);
        // Ashes of the Condemned's stream: the Tormented Spirits of the area level (TormentSpirits).
        else if (skill == "ChestSummonTormentContinous")
            rows = ClientTables.TableOrEmpty("TormentSpirits")
                .Where(r => level >= (r.IntOrNull("MinZoneLevel") ?? 0) && level <= (r.IntOrNull("MaxZoneLevel") ?? 100) && (r.IntOrNull("SpawnWeight") ?? 0) > 0)
                .Select(r => r.IntOrNull("MonsterVarietiesKey") ?? -1);
        // Rallying's stream: the area's own monsters.
        else if (skill == "ChestSummonMonstersContinuous")
            rows = (InstancePacks(player)?.Scattered ?? []).SelectMany(p => p.Pack.Entries).Select(e => e.Variety);
        else return [];
        return [.. rows.Distinct().Where(r => r >= 0 && Monsters.Find(r.ToString()) is { Supported: true })];
    }

    /// <summary>Move due waves to pending. Weylam's next wave can also start when the current pirates are dead.</summary>
    static Box ReleaseWaves(Box box, DateTime now, bool weylamCleared = false)
    {
        if (box.Waves.Count == 0) return box;
        List<Wave>? due = null;
        bool weylamPending = box.Pending.Any(WeylamPirates);
        bool weylamReleased = false;
        foreach (var wave in box.Waves)
        {
            if (wave.Weylam && (weylamPending || weylamReleased)) continue;
            if (wave.AtTicks > now.Ticks && !(wave.Weylam && weylamCleared)) continue;
            (due ??= []).Add(wave);
            if (wave.Weylam) weylamReleased = true;
        }
        if (due is null) return box;
        foreach (var wave in due) box.Pending.AddRange(wave.Spawns);
        return box with
        {
            Waves = [.. box.Waves.Except(due)],
            WeylamGuards = weylamReleased ? [] : box.WeylamGuards,
        };
    }
}
