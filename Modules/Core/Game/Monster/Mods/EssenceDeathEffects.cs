using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public const string EssenceExplosiveInsect = "Metadata/Monsters/InsectMinion/EssenceInsectWildExplosiveColossal";
    public const string EssenceExplosiveCrawler = "Metadata/Monsters/InsectMinion/EssenceInsectWildExplosive";
    public const uint EssenceInsectDeathStat = Stat.EssenceDeliriumSpawnMonsterOnDeathVariation;
    public const string EssenceInsectDeathMod = "EssenceInsectSummonedOnDeath";
    public const uint SufferingDeathStat = Stat.EssenceSufferingSpawnMonsterOnDeathVariation;
    public const string SufferingArcticGolem = "Metadata/Monsters/RockGolem/EssenceArcticGolemSummoned";
    public const uint RemnantDeathStat = Stat.EssenceCorruptSpawnMonsterOnDeathVariation;
    public const string RemnantFleshmonster = "Metadata/Monsters/Essence/EssenceFleshmonsterSummonedOnDeath";
    const string EssenceInsectEffect = "InsectSuicideExplosionHuge";
    const string EssenceCrawlerEffect = "InsectSuicideExplosionLarge";
    const string SpawnKamikazeEffect = "SpawnSuicideExplosion";
    const string BanditKamikazeEffect = "BanditSuicideExplosion";
    const string InsectKamikazeEffect = "InsectSuicideExplosion";
    const string BetrayalZombieSuicideEffect = "BetrayalZombieSuicideExplosion";
    const string PyroSuicideEffect = "PyroSuicideExplosion";
    const string PyroBlightBossSuicideEffect = "PyroSuicideExplosionBlightBoss";
    const string BlightZombieSuicideEffect = "BlightZombieSuicideExplosion";
    const string BlightCorpseWheelSuicideEffect = "BlightCorpseWheelSuicideExplosion";
    const string HarvestSpitterSuicideEffect = "HarvestSpitterSuicideExplosion";
    const string MapDemonSuicideEffect = "MapDemonSuicideExplosion";
    const string BlightBanditSuicideEffect = "BlightBanditSuicideExplosion";
    const string BlightSpawnSuicideEffect = "BlightSpawnSuicideExplosion";
    public const string UberMapVolatileCore = "Metadata/Monsters/VolatileCore/VolatileCoreUberMap";
    const string ValdoVolatileCore = "Metadata/Monsters/VolatileCore/VolatileCoreSupporter";
    const int UberVolatileExplosion = 2709;
    const int ValdoVolatileExplosion = 2707;

    static int? MapVolatileExplosion(string? varietyId) => varietyId switch
    {
        UberMapVolatileCore => UberVolatileExplosion,
        ValdoVolatileCore => ValdoVolatileExplosion,
        _ => null,
    };
    // SuicideExplosion::execute (3.29.3d, 141a462cc): floor(15 * radius_percentage / 100).
    const int EssenceInsectBaseRadius = 15;
    public static bool IsEssenceExplosiveInsect(string? varietyId) =>
        varietyId is EssenceExplosiveInsect or EssenceExplosiveCrawler;
    public static string? ChasingSuicideEffectFor(string? varietyId) => varietyId switch
    {
        EssenceExplosiveInsect => EssenceInsectEffect,
        EssenceExplosiveCrawler => EssenceCrawlerEffect,
        "Metadata/Monsters/Spawn/SpawnKamikaze"
            or "Metadata/Monsters/Spawn/SpawnMervielSummonKamikaze"
            or "Metadata/Monsters/Spawn/SpawnMervielSummonKamikazeGauntlet"
            or "Metadata/Monsters/Spawn/SummonedExplodingSpawn"
            or "Metadata/Monsters/Spawn/StrIntMissionSpawnKamikaze" => SpawnKamikazeEffect,
        "Metadata/Monsters/Bandits/BanditMeleeKamikaze"
            or "Metadata/Monsters/Bandits/BanditMeleeKamikazeSpawnerMap"
            or "Metadata/Monsters/Bandits/BanditTormentKamikaze"
            or "Metadata/Monsters/Bandits/BanditProphecyKamikaze"
            or "Metadata/Monsters/Bandits/StrIntMissionBanditKamikaze"
            or "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikaze_"
            or "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikazeFast" => BanditKamikazeEffect,
        "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikazeBoss" => BlightBanditSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Generic/SpawnKamikaze"
            or "Metadata/Monsters/LeagueBlight/Generic/SpawnKamikazeHunter" => BlightSpawnSuicideEffect,
        "Metadata/Monsters/DemonModular/KamikazeLightningMiscreation" => MapDemonSuicideEffect,
        "Metadata/Monsters/InsectMinion/InsectMinion"
            or "Metadata/Monsters/InsectMinion/InsectMinionSpawned" => InsectKamikazeEffect,
        "Metadata/Monsters/LeagueBetrayal/BetrayalZombie"
            or "Metadata/Monsters/LeagueBetrayal/BetrayalZombieSpawned"
            or "Metadata/Monsters/LeagueBetrayal/BetrayalZombieSiegeGuard"
            or "Metadata/Monsters/LeagueNecropolis/BetrayalZombieNecropolis" => BetrayalZombieSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Generic/BlightGenericZombieBossMinions" => BlightZombieSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Lightning/BlightLightningVolatileCorpseWheel" => BlightCorpseWheelSuicideEffect,
        "Metadata/Monsters/LeagueHarvest/Blue/HarvestShieldcrabT2VolatileSpitter" => HarvestSpitterSuicideEffect,
        _ => null,
    };
    public static bool IsChasingSuicideMonster(string? varietyId) =>
        ChasingSuicideEffectFor(varietyId) is not null || MapVolatileExplosion(varietyId) is not null;
    // The five the client marks with mod 6591 MonsterExplodesOnItsTargetOnLowLifeText (client.db MonsterVarieties
    // 1674, 1675, 3749, 7960, 7961): they fight with their own kit at full life, and once they are on low life they
    // run at their target and detonate once. Hazarat is the Blight boss form, so its own blast skill goes out.
    public static string? LowLifeSuicideEffectFor(string? varietyId) => varietyId switch
    {
        "Metadata/Monsters/Pyromaniac/PyromaniacFire"
            or "Metadata/Monsters/Pyromaniac/PyromaniacFireHellscape"
            or "Metadata/Monsters/Pyromaniac/StrIntMissionPyromaniac"
            or "Metadata/Monsters/LeagueBlight/Fire/BlightFirePyromaniac" => PyroSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Fire/BlightFirePyromaniacBoss" => PyroBlightBossSuicideEffect,
        _ => null,
    };
    // The mark the AI pass writes on the first low-life planning of such a monster, so the readers that run after the
    // spawn (the action pipeline, the blast commit, the golem ally hits) treat it as a chaser from then on.
    public sealed class LowLifeSuicideMark
    {
        public readonly string Effect;
        public bool Exploded;
        public LowLifeSuicideMark(string effect) => Effect = effect;
    }
    static readonly RuleTable<SpawnedMonster, LowLifeSuicideMark> LowLifeSuicideMarks = new();
    public static bool IsChasingSuicideMonster(SpawnedMonster monster) =>
        LowLifeSuicideMarks.TryGetValue(monster, out _) || IsChasingSuicideMonster(monster.Variety?.Id);
    public static string EssenceInsectEffectFor(SpawnedMonster monster) =>
        LowLifeSuicideMarks.TryGetValue(monster, out var mark) ? mark.Effect : EssenceInsectEffectFor(monster.Variety?.Id);
    public static string EssenceInsectEffectFor(string? varietyId) =>
        ChasingSuicideEffectFor(varietyId) ?? EssenceInsectEffect;
    public sealed record EssenceDeathDefinition(int Variety, int Count)
    {
        /// <summary>A staged death spawn: the stat and variation the spawned monster carries so its own death brings the
        /// next stage (Anguish's rubble fractures 1st → 2nd → 3rd). Null for a one-stage spawn.</summary>
        public uint? NextStat { get; init; }
        public int NextVariation { get; init; }
        public bool Fractured { get; init; }
        internal bool MapBossDuplicate { get; init; }
    }
    public sealed class EssenceDeathSpawn(InstanceState instance, uint parent, byte level, (int X, int Y) at,
        EssenceDeathDefinition definition)
    {
        public InstanceState Instance { get; } = instance;
        public uint Parent { get; } = parent;
        public byte Level { get; } = level;
        public (int X, int Y) At { get; } = at;
        public EssenceDeathDefinition Definition { get; } = definition;
        internal Player? Claim;
        internal int Created;
    }
    sealed class EssenceDeathQueue { public readonly List<EssenceDeathSpawn> Pending = []; public readonly List<(int X, int Y)> Novas = []; }
    static readonly RuleTable<InstanceState, EssenceDeathQueue> EssenceDeathQueues = new();
    static readonly RuleTable<SpawnedMonster, object> EssenceDeathReceipts = new();
    static readonly object DeathSpawnRolled = new();

    /// <summary>The essence on-death stats and the variety each accepts. Anguish's rubble stages chain through
    /// NextStat/NextVariation; Delirium's insect, Suffering's Arctic Golem and Remnant's Fleshmonsters are one stage.</summary>
    static readonly (uint Stat, string Variety)[] EssenceDeathSources =
    [
        (EssenceInsectDeathStat, EssenceExplosiveInsect),
        (SufferingDeathStat, SufferingArcticGolem),
        (Stat.TormentedNecromancerSpawnMonsterOnDeathVariation,
            "Metadata/Monsters/RaisedSkeletons/SkeletonMeleeFireTormentNecromancer"),
        (RemnantDeathStat, RemnantFleshmonster),
        (Stat.EssenceAnguishSpawnMonsterOnDeathVariation, MapEssences.AnguishRubbleFirst),
        (Stat.EssenceAnguishSpawnMonsterOnDeathVariation, MapEssences.AnguishRubbleSecond),
        (Stat.EssenceAnguishSpawnMonsterOnDeathVariation, MapEssences.AnguishRubbleThird),
    ];

    static readonly string[] MutilatorDeathWeapons =
    [
        "Metadata/Monsters/AnimatedItem/TormentAnimatedWeaponSword",
        "Metadata/Monsters/AnimatedItem/TormentAnimatedWeaponAxe",
        "Metadata/Monsters/AnimatedItem/TormentAnimatedWeaponDagger",
        "Metadata/Monsters/AnimatedItem/TormentAnimatedWeaponClaw",
        "Metadata/Monsters/AnimatedItem/TormentAnimatedWeaponRapier",
    ];

    static EssenceDeathDefinition? MutilatorDeathDefinitionFor(int variation, Random random)
    {
        // This native death row names a weapon group instead of setting MonsterVarietiesKey.
        if (variation <= 0 || ClientTables.Table("SummonedSpecificMonstersOnDeath").Row(variation - 1) is not { } row
            || row.TextOrNull("Id") != "TormentMutilatorAnimatedWeapons") return null;
        var weapons = MutilatorDeathWeapons.Select(Monsters.Find).OfType<MonsterCatalog.Variety>()
            .Where(weapon => weapon.Supported).ToArray();
        return weapons.Length == 0 ? null : new(weapons[random.Next(weapons.Length)].Row, Math.Max(1, row.Int("__col4")));
    }

    public static EssenceDeathDefinition? EssenceDeathDefinitionFor(int variation, string? accept = null)
    {
        if (variation <= 0 || ClientTables.Table("SummonedSpecificMonstersOnDeath").Row(variation - 1) is not { } row
            || row.IntOrNull("MonsterVarietiesKey") is not int variety || (accept is not null && Monsters.Find(variety.ToString())?.Id != accept))
            return null;
        var definition = new EssenceDeathDefinition(variety, Math.Max(1, row.Int("__col4")));
        return accept == MapEssences.AnguishRubbleFirst
            ? definition with { NextStat = Stat.EssenceAnguishSpawnMonsterOnDeathVariation, NextVariation = 7 }
            : accept == MapEssences.AnguishRubbleSecond
                ? definition with { NextStat = Stat.EssenceAnguishSpawnMonsterOnDeathVariation, NextVariation = 8 }
                : definition;
    }

    static EssenceDeathDefinition? MapBossDuplicateOnDeath(Player player, uint id, SpawnedMonster source)
    {
        if (source.Rarity != MonsterRarity.Rare
            || MapModsOf(player)?.Get(Stat.MapRareMonstersSpawnMapBossOnDeathChancePct) is not int chance || chance <= 0)
            return null;
        // The accepted death may be seen by more than one combat path. An unsuccessful roll is fixed for this monster too.
        var random = new Random(unchecked((int)(player.Seed ^ (id * 0x9e3779b9u) ^ 0x56444d42u)));
        if (!RandomRolls.Chance(chance, 100, random)) return null;

        int[] bosses = [.. (Packs.For(player.Layout.Id)?.Bosses ?? []).Distinct()
            .Where(row => Monsters.Find(row.ToString()) is { Supported: true })];
        return bosses.Length == 0 ? null
            : new EssenceDeathDefinition(bosses[random.Next(bosses.Length)], 1) { MapBossDuplicate = true };
    }

    public static bool HasPendingMapBossDuplicate(InstanceState instance) =>
        EssenceDeathQueues.TryGetValue(instance, out var queue) && queue.Pending.Any(s => s.Definition.MapBossDuplicate);

    public static bool QueueEssenceDeathSpawnLocked(Player player, uint id, SpawnedMonster source)
    {
        if (!CurrentGameWork || !source.Hostile || !source.Dead && source.Life > 0 || player.Instance is not { } instance
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), source)
            || EssenceDeathReceipts.TryGetValue(source, out _)) return false;
        // A multi-essence rare can carry more than one on-death summon (e.g. Suffering + Anguish + Delirium); queue
        // every matching source while recording one receipt so the same death is never queued twice.
        List<EssenceDeathDefinition>? definitions = null;
        foreach (var (stat, accept) in EssenceDeathSources)
            if (source.Effects[stat] is > 0 and var v && EssenceDeathDefinitionFor(v, accept) is { } d)
                (definitions ??= []).Add(d);
        if (MapBossDuplicateOnDeath(player, id, source) is { } duplicate)
            (definitions ??= []).Add(duplicate);
        if (source.Effects[Stat.TormentedMutilatorSpawnMonsterOnDeathVariation] is > 0 and var mutilator
            && MutilatorDeathDefinitionFor(mutilator, AreaRng(player)) is { } weapon)
            (definitions ??= []).Add(weapon);
        var rewardedMap = !MonsterGivesNoRewards(source) ? MapModsOf(player) : null;
        var map = source.Rarity == MonsterRarity.Rare ? rewardedMap : null;
        int valdoVolatileChance = rewardedMap?.Get(Stat.MapSupporterVolatileOnDeathChancePct) ?? 0;
        if (valdoVolatileChance > 0 && Monsters.Find(ValdoVolatileCore) is { Supported: true } valdoCore
            && RandomRolls.Chance(valdoVolatileChance, 100, AreaRng(player)))
            (definitions ??= []).Add(new(valdoCore.Row, 1));
        int volatileChance = map?.Get(Stat.MapRareMonsterVolatileOnDeathPct) ?? 0;
        if (volatileChance > 0 && EssenceDeathDefinitionFor(21, UberMapVolatileCore) is { } core
            && RandomRolls.Chance(volatileChance, 100, AreaRng(player)))
            (definitions ??= []).Add(core);
        int fractureChance = source is { Variety.Supported: true } && source.Effects[Stat.MonsterDoNotFracture] == 0
            ? map?.Get(Stat.MapRareMonsterFractureOnDeathChancePct) ?? 0 : 0;
        // The map modifier gives the probability. The local implementation uses four ordinary copies.
        if (fractureChance > 0 && source.Variety is { } variety && RandomRolls.Chance(fractureChance, 100, AreaRng(player)))
            (definitions ??= []).Add(new(variety.Row, 4) { Fractured = true });
        // "of Decaying" (map_monster_elder_nova_on_death_%_chance, MapStat 20229 of SummonedSpecificMonstersOnDeathStats row 12):
        // only the Unstable Tentacle Fiends the same mod adds roll it (estimated: no client source says which monsters do).
        int novaChance = source.Variety?.Id == MapStatMonsters.UnstableTentacleFiend && !MonsterGivesNoRewards(source)
            ? MapModsOf(player)?.Get(Stat.MapMonsterElderNovaOnDeathPctChance) ?? 0 : 0;
        if (definitions is null && valdoVolatileChance <= 0 && volatileChance <= 0 && fractureChance <= 0 && novaChance <= 0) return false;
        EssenceDeathReceipts.Add(source, DeathSpawnRolled);
        var at = source.Walk.Position(AreaTime(player));
        // Started from the monster runner's tick (TickEssenceDeathSpawns), not here: this runs inside a locked kill commit.
        if (novaChance > 0 && RandomRolls.Chance(novaChance, 100, AreaRng(player)))
            EssenceDeathQueues.GetOrCreateValue(instance).Novas.Add(at);
        if (definitions is null) return false;
        var queue = EssenceDeathQueues.GetOrCreateValue(instance).Pending;
        foreach (var definition in definitions)
            queue.Add(new(instance, id, definition.MapBossDuplicate && MapRunOf(player) is { Area.Level: > 0 } mapRun
                ? (byte)Math.Clamp((int)mapRun.Area.Level, 1, 100) : source.Level, at, definition));
        return true;
    }

    // The instance keeps an accepted death if its killer leaves before the native create. A runner claims it only
    // until that connection leaves or loses the world; birth and acknowledgement share SpawnMonster's send gate.
    public static IReadOnlyList<EssenceDeathSpawn> ClaimEssenceDeathSpawnsLocked(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)
            || player.Instance is not { } instance || !EssenceDeathQueues.TryGetValue(instance, out var queue)) return [];
        List<EssenceDeathSpawn> result = [];
        foreach (var spawn in queue.Pending)
        {
            if (spawn.Claim is { Closed: false, LeavingArea: false } claim && ReferenceEquals(claim.Instance, spawn.Instance)
                && IsMonsterRunner(claim)) continue;
            spawn.Claim = player;
            result.Add(spawn);
        }
        return result;
    }

    public static bool EssenceDeathSpawnCurrentLocked(Player player, EssenceDeathSpawn spawn) =>
        CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(spawn.Instance, player.Instance)
        && IsMonsterRunner(player) && ReferenceEquals(spawn.Claim, player) && spawn.Created < spawn.Definition.Count;

    public static void CompleteEssenceDeathSpawnLocked(Player player, EssenceDeathSpawn spawn, bool admitted)
    {
        if (!ReferenceEquals(spawn.Claim, player) || spawn.Created >= spawn.Definition.Count) return;
        if (admitted && ++spawn.Created >= spawn.Definition.Count && EssenceDeathQueues.TryGetValue(spawn.Instance, out var queue))
            queue.Pending.Remove(spawn);
        if (!admitted) spawn.Claim = null;
    }

    public static async Task TickEssenceDeathSpawns(Player player)
    {
        if (CurrentGameWork && !player.Closed && !player.LeavingArea && !player.Paused && IsMonsterRunner(player)
            && player.Instance is { } novaInstance && EssenceDeathQueues.TryGetValue(novaInstance, out var novaQueue)
            && novaQueue.Novas.Count > 0)
        {
            var novas = novaQueue.Novas.ToArray();
            novaQueue.Novas.Clear();
            foreach (var spot in novas) _ = MapStrongboxes.CastElderNova(player, spot);
        }
        IReadOnlyList<EssenceDeathSpawn> due = ClaimEssenceDeathSpawnsLocked(player);
        foreach (var spawn in due)
        {
            try
            {
                if (Monsters.Find(spawn.Definition.Variety.ToString()) is not { Supported: true } variety) continue;
                bool fractured = spawn.Definition.Fractured;
                if (fractured) variety = variety with { LifeData = variety.LifeData with { CorpseUsable = false } };
                bool mapBoss = spawn.Definition.MapBossDuplicate;
                var rarity = mapBoss ? MonsterRarity.Unique : MonsterRarity.Normal;
                var deathKit = mapBoss || fractured || IsChasingSuicideMonster(variety.Id)
                    ? null : BossKits.SummonKit(player, variety, spawn.Level);
                while (true)
                {
                    if (!EssenceDeathSpawnCurrentLocked(player, spawn)) break;
                    var at = spawn.At;
                    if (fractured)
                    {
                        double angle = Math.Tau * spawn.Created / spawn.Definition.Count;
                        at = CampaignBossHelpers.WalkableNear(player, (at.X + (int)Math.Round(4 * Math.Cos(angle)),
                            at.Y + (int)Math.Round(4 * Math.Sin(angle))));
                    }
                    uint created = await SpawnMonster(player, variety, spawn.Level, rarity,
                        at.X, at.Y, alone: true, unrisen: false, extraKit: deathKit,
                        ownedAdmission: () => EssenceDeathSpawnCurrentLocked(player, spawn),
                        owned: (_, child) =>
                        {
                            if (!mapBoss) child.SummonerId = spawn.Parent;
                            child.Aggro = true;
                            if (fractured || MapVolatileExplosion(variety.Id) is not null) child.NoRewards = true;
                            if (spawn.Definition.NextStat is { } next && spawn.Definition.NextVariation > 0)
                                child.EncounterStats = new Dictionary<uint, int> { [next] = spawn.Definition.NextVariation };
                            CompleteEssenceDeathSpawnLocked(player, spawn, true);
                        });
                    if (created == 0) break;
                    Console.WriteLine($"[map-content] {(mapBoss ? "map boss duplicate" : "essence death")} source=0x{spawn.Parent:x} spawn=0x{created:x}: {variety.Id}");
                }
            }
            finally
            {
                CompleteEssenceDeathSpawnLocked(player, spawn, false);
            }
        }
    }

    static (int Effect, Dictionary<uint, int> Stats) EssenceInsectStats(Player player, byte level, string effectId = EssenceInsectEffect)
    {
        int effect = SkillsFor(player).EffectRow(effectId);
        return (effect, GolemData.Skill(SkillsFor(player), effect, level).Stats);
    }

    // The insects and the bandits carry their explosion damage under the secondary fire pair; the five new suicide
    // effects carry it under spell_minimum/maximum_base_{fire,cold,lightning} (client.db GrantedEffectStatSetsPerLevel
    // FloatStats rows 1476-1482). Pick the pair the effect actually has, at its own type, so the blast hurts.
    static (DamageType Type, int Min, int Max) SuicideDamage(Dictionary<uint, int> stats)
    {
        (DamageType Type, uint Min, uint Max)[] pairs =
        [
            (DamageType.Fire, Stat.SecondaryMinimumBaseFireDamage, Stat.SecondaryMaximumBaseFireDamage),
            (DamageType.Fire, Stat.SpellMinimumBaseFireDamage, Stat.SpellMaximumBaseFireDamage),
            (DamageType.Cold, Stat.SpellMinimumBaseColdDamage, Stat.SpellMaximumBaseColdDamage),
            (DamageType.Lightning, Stat.SpellMinimumBaseLightningDamage, Stat.SpellMaximumBaseLightningDamage),
            (DamageType.Lightning, Stat.SecondaryMinimumBaseLightningDamage, Stat.SecondaryMaximumBaseLightningDamage),
            (DamageType.Physical, Stat.SecondaryMinimumBasePhysicalDamage, Stat.SecondaryMaximumBasePhysicalDamage),
        ];
        foreach (var (type, minKey, maxKey) in pairs)
        {
            int min = stats.GetValueOrDefault(minKey), max = stats.GetValueOrDefault(maxKey);
            if (max > 0) return (type, min, max);
        }
        return (DamageType.Fire, 0, 0);
    }

    public static MonsterAttack EssenceInsectAttack(Player player, byte level, ushort skillId, MonsterModEffects mods,
        string effectId = EssenceInsectEffect)
    {
        var (effect, stats) = EssenceInsectStats(player, level, effectId);
        int Get(uint k) => stats.GetValueOrDefault(k);
        var (damageType, dMin, dMax) = SuicideDamage(stats);
        var damage = DamagePacket.Of(damageType, dMin, dMax);
        int more = Get(Stat.ActiveSkillDamagePlusPctFinal);
        if (more != 0) damage = damage.Scale(Math.Max(0, 1 + more / 100d));
        double seconds = mods.CastSeconds(SkillsFor(player).CastTimeMs(effect) / 1000d);
        double reach = 6 * Math.Max(0, 1 + Get(Stat.SpellMaximumActionDistancePlusPct) / 100d);
        return new(skillId, seconds, reach, mods.Hit(damage)) { Effect = effect, Spell = true, Secondary = true };
    }

    public static IReadOnlyList<(uint, int)> EssenceInsectSkillStats(Player player, MonsterAttack attack,
        IReadOnlyList<(uint, int)> own, MonsterModEffects? effects = null, string effectId = EssenceInsectEffect)
    {
        var (_, raw) = EssenceInsectStats(player, 1, effectId);
        var stats = new Dictionary<uint, int>(raw);
        int Get(uint k) => stats.GetValueOrDefault(k) + (effects?[k] ?? 0);
        stats[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] = SkillArea.RadiusPercent(Get, spell: true);
        stats[Stat.SecondaryMinimumBaseFireDamage] = (int)Math.Floor(attack.Damage[DamageType.Fire].Min);
        stats[Stat.SecondaryMaximumBaseFireDamage] = (int)Math.Floor(attack.Damage[DamageType.Fire].Max);
        foreach (var (key, value) in own) stats[key] = value;
        return [.. stats.Select(s => (s.Key, s.Value))];
    }

    public static int EssenceInsectRadius(Player player, MonsterModEffects? effects = null, string effectId = EssenceInsectEffect)
    {
        var (_, stats) = EssenceInsectStats(player, 1, effectId);
        return SkillArea.Radius(EssenceInsectBaseRadius,
            k => stats.GetValueOrDefault(k) + (effects?[k] ?? 0), spell: true);
    }

    static MonsterAttack MapVolatileCoreAttack(Player player, MonsterCatalog.Variety variety, byte level, ushort skillId,
        MonsterModEffects mods, int effect)
    {
        var stats = NativeMonsterSkillStats(SkillsFor(player), effect, level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        var fire = DamagePacket.Of(DamageType.Fire, Get(Stat.SpellMinimumBaseFireDamage), Get(Stat.SpellMaximumBaseFireDamage));
        double seconds = mods.CastSeconds(SkillsFor(player).CastTimeMs(effect) / 1000d);
        return new(skillId, seconds, variety.AttackRange, mods.Hit(fire, level))
        {
            Effect = effect,
            Spell = true,
            Secondary = true,
            Release = new("spellcast", .75, null, false),
        };
    }

    public sealed record EssenceInsectBlast(InstanceState Instance, (int X, int Y) At, int Radius);
    sealed record EssenceInsectContact(uint Id, SpawnedMonster Monster, MonsterAttack Attack, int Action);
    sealed class EssenceInsectContacts { public readonly List<EssenceInsectContact> Pending = []; }
    static readonly RuleTable<InstanceState, EssenceInsectContacts> InsectContacts = new();

    static void QueueEssenceInsectContactLocked(Player player, uint id, SpawnedMonster insect, MonsterAttack attack, int action)
    {
        insect.BusyUntil = double.PositiveInfinity;
        InsectContacts.GetOrCreateValue(player.Instance).Pending.Add(new(id, insect, attack, action));
    }

    public static async Task TickEssenceInsectContacts(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)
            || player.Instance is not { } instance || !InsectContacts.TryGetValue(instance, out var contacts)
            || contacts.Pending.Count == 0) return;
        EssenceInsectContact[] pending = [.. contacts.Pending];
        contacts.Pending.Clear();
        foreach (var contact in pending)
            try { await ExplodeEssenceInsect(player, contact.Id, contact.Monster, contact.Attack, contact.Action); }
            finally
            {
                if (!contact.Monster.Dead && contact.Monster.ActionGeneration == contact.Action
                    && double.IsPositiveInfinity(contact.Monster.BusyUntil)) contact.Monster.BusyUntil = AreaTime(player);
            }
    }

    public static EssenceInsectBlast? CommitEssenceInsectExplosionLocked(Player player, uint id, SpawnedMonster insect, int action)
    {
        var varietyId = insect.Variety?.Id;
        double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
        // The low-life detonation fires once: a monster that has already exploded is not exploded again.
        if (LowLifeSuicideMarks.TryGetValue(insect, out var exploded) && exploded.Exploded) return null;
        if (!IsChasingSuicideMonster(insect) || player.Paused || !MonsterActionCurrent(player, id, insect, action)
            || MonsterActionFactor(insect, now) <= 0) return null;
        var at = insect.Walk.Position(now);
        insect.Life = 0;
        insect.Dead = true;
        if (SpreadContagionLocked(player, id, insect, now) is { } contagion && player.Connection.PlayerSent)
            player.KillShares.Enqueue(_ => ShowContagionSpread(player, contagion.At, contagion.Radius, contagion.Ao));
        insect.DeathSkillsTriggered = true;
        // grant_kill_to_target_when_exploding_self on the suicide skill: the player the monster exploded on gets the
        // kill's rewards as on an ordinary hit kill; without the stat, self-destruction earns none.
        int suicideEffect = SkillsFor(player).EffectRow(EssenceInsectEffectFor(insect));
        var suicideStats = suicideEffect < 0
            ? new Dictionary<uint, int>()
            : GolemData.Skill(SkillsFor(player), suicideEffect, insect.Level).Stats;
        insect.NoRewards = suicideEffect < 0 || suicideStats.GetValueOrDefault(Stat.GrantKillToTargetWhenExplodingSelf) <= 0;
        insect.ActionGeneration++;
        insect.Walk.Teleport(at.X, at.Y, now);
        int radius = MapVolatileExplosion(varietyId) is not null
            ? SkillArea.Radius(EssenceInsectBaseRadius, key => insect.Effects[key], spell: true)
            : EssenceInsectRadius(player, insect.Mods.Effects, EssenceInsectEffectFor(insect));
        if (LowLifeSuicideMarks.TryGetValue(insect, out var mark)) mark.Exploded = true;
        return new(player.Instance, at, radius);
    }

    public static bool InEssenceInsectBlast(EssenceInsectBlast blast, (int X, int Y) at) =>
        Math.Pow((double)at.X - blast.At.X, 2) + Math.Pow((double)at.Y - blast.At.Y, 2) <= (double)blast.Radius * blast.Radius;

    static async Task ExplodeEssenceInsect(Player player,
        uint id, SpawnedMonster insect, MonsterAttack attack, int action)
    {
        EssenceInsectBlast? blast = null;
        if (!await SendMonsterAction(player, id, insect, action, () =>
        {
            blast = CommitEssenceInsectExplosionLocked(player, id, insect, action);
            return blast is null ? null : [.. InstanceProtocol.ActionEnded(id),
                .. InstanceEntities.StatsUpdate(id, [(Stat.HideMiniLifeBar, 1)]), .. InstanceProtocol.LifeUpdate(id, 0)];
        }, "Chasing monster detonates")) return;
        var accepted = blast!;
        var members = player.Instance.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray();
        foreach (var member in members)
            await ArenaHazards.Hit(member, id, insect, attack, at => InEssenceInsectBlast(accepted, at),
                () => CurrentGameWork && ReferenceEquals(member.Instance, accepted.Instance));
        // grant_kill_to_target_when_exploding_self: the player the monster exploded on gets the kill through the
        // ordinary hit-kill funnel (experience, flask charges, on-kill effects, drops), once, as Fact 4's player.
        if (!insect.NoRewards)
            await MonsterKilledBy(player, id, insect, playerKill: true, byHit: false);
        await SendRemainingMonsters(player);
    }
}
