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
    const string BlightBanditSuicideEffect = "BlightBanditSuicideExplosion";
    const string BlightSpawnSuicideEffect = "BlightSpawnSuicideExplosion";
    // The Consuming Phantasm's one skill plays its death clip (ConsumePhantasm.act: SpellAreaOfEffect = "@Death"), so
    // the map variety and Eldritch Depths' (the same type, distances and damage multiplier) chase the player and burst,
    // in the circle of its GeometryAttack row.
    const string ConsumePhantasmEffect = "GSConsumePhantasmExplode";
    const string ConsumePhantasmMap = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumePhantasm";
    const string ConsumePhantasmDeepwater =
        "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumePhantasmDeepwater";
    public const string UberMapVolatileCore = "Metadata/Monsters/VolatileCore/VolatileCoreUberMap";
    const string ValdoVolatileCore = "Metadata/Monsters/VolatileCore/VolatileCoreSupporter";
    public const string ToxicVolatile = "Metadata/Monsters/LeagueArchnemesis/ToxicVolatile_";
    public const string ToxicVolatilesMod = "MonsterModToxicVolatiles";
    const string ToxicVolatileSummon = "SSMArchnemesisToxicVolatile";
    const string ToxicVolatileEffect = "ArchnemesisToxicVolatileSuicideExplosion";
    const string ToxicVolatileGround = "CGEArchnemesisCausticGround";
    // "They also now explode after 10 seconds at their location" (poewiki, Version 3.18.0c).
    public const double ToxicVolatileFuseSeconds = 10;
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
    // The monsters that run at their target and explode. Of the ones added here, the Blight bandits and spawn carry the
    // client's MonsterExplodesOnItsTargetText; the Betrayal and Blight zombies, the Blight corpse wheel and the Harvest
    // spitter do not, and are listed because their skill lists have the bandits' shape: the blast, at most a basic
    // melee, which a chaser never uses, and the Betrayal zombies' emerge walk. Freidrich's slaves, whose list also
    // holds a Boiling Blood skill, stay out.
    public static string? ChasingSuicideEffectFor(string? varietyId) => varietyId switch
    {
        EssenceExplosiveInsect => EssenceInsectEffect,
        EssenceExplosiveCrawler => EssenceCrawlerEffect,
        ToxicVolatile => ToxicVolatileEffect,
        "Metadata/Monsters/Spawn/SpawnKamikaze"
            or "Metadata/Monsters/Spawn/SpawnMervielSummonKamikaze"
            or "Metadata/Monsters/Spawn/SpawnMervielSummonKamikazeGauntlet"
            or "Metadata/Monsters/Spawn/SummonedExplodingSpawn"
            or "Metadata/Monsters/Spawn/StrIntMissionSpawnKamikaze" => SpawnKamikazeEffect,
        "Metadata/Monsters/Bandits/BanditMeleeKamikaze"
            or "Metadata/Monsters/Bandits/BanditMeleeKamikazeSpawnerMap"
            or "Metadata/Monsters/Bandits/BanditTormentKamikaze"
            or "Metadata/Monsters/Bandits/BanditProphecyKamikaze"
            or "Metadata/Monsters/Bandits/StrIntMissionBanditKamikaze" => BanditKamikazeEffect,
        "Metadata/Monsters/InsectMinion/InsectMinion"
            or "Metadata/Monsters/InsectMinion/InsectMinionSpawned" => InsectKamikazeEffect,
        ConsumePhantasmMap or ConsumePhantasmDeepwater => ConsumePhantasmEffect,
        _ => AddedChaserEffectFor(varietyId),
    };
    // The chasers that fought with their ordinary attack selection before they joined the list. An ally spawn of one
    // keeps that attack (Monsters.cs SpawnMonster): an ally's swing has no blast branch, so it would never explode.
    static string? AddedChaserEffectFor(string? varietyId) => varietyId switch
    {
        "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikaze_"
            or "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikazeFast" => BanditKamikazeEffect,
        "Metadata/Monsters/LeagueBlight/Generic/BanditMeleeKamikazeBoss" => BlightBanditSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Generic/SpawnKamikaze"
            or "Metadata/Monsters/LeagueBlight/Generic/SpawnKamikazeHunter" => BlightSpawnSuicideEffect,
        "Metadata/Monsters/LeagueBetrayal/BetrayalZombie"
            or "Metadata/Monsters/LeagueBetrayal/BetrayalZombieSpawned"
            or "Metadata/Monsters/LeagueBetrayal/BetrayalZombieSiegeGuard"
            or "Metadata/Monsters/LeagueNecropolis/BetrayalZombieNecropolis" => BetrayalZombieSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Generic/BlightGenericZombieBossMinions" => BlightZombieSuicideEffect,
        "Metadata/Monsters/LeagueBlight/Lightning/BlightLightningVolatileCorpseWheel" => BlightCorpseWheelSuicideEffect,
        "Metadata/Monsters/LeagueHarvest/Blue/HarvestShieldcrabT2VolatileSpitter" => HarvestSpitterSuicideEffect,
        _ => null,
    };
    // The chaser effect a spawn fights with: none for an ally of an added chaser.
    static string? SpawnChaserEffectFor(string? varietyId, bool friendly) =>
        friendly && AddedChaserEffectFor(varietyId) is not null ? null : ChasingSuicideEffectFor(varietyId);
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
    // Whether an action that already started with this attack is the suicide blast: always for a monster that only
    // ever suicides; for a low-life one only when the attack is the mark's own effect. The mark is set on the first
    // low-life pass, but the attack swap waits for the monster to be free, so a swing of its own attack that started
    // before the swap lands as that attack even when the mark came before its contact.
    public static bool IsSuicideAttack(Player player, SpawnedMonster monster, MonsterAttack attack) =>
        IsChasingSuicideMonster(monster.Variety?.Id)
        || LowLifeSuicideMarks.TryGetValue(monster, out var mark) && attack.Effect == SkillsFor(player).EffectRow(mark.Effect);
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

    /// <summary>"Caustic Orb on Death" (Mods <c>MonsterModToxicVolatiles</c>): its daemon casts
    /// <c>SSMArchnemesisToxicVolatile</c> once, whose stats name the volatile and how many.</summary>
    static EssenceDeathDefinition? ToxicVolatilesOnDeath(Player player, SpawnedMonster source)
    {
        if ((MonsterModRolls?.Mods ?? Items?.Mods)?.ById(ToxicVolatilesMod)?.Hash is not { } hash
            || !source.Mods.Mods.Any(mod => mod.Hash == hash)) return null;
        var catalog = SkillsFor(player);
        return catalog.MonsterSummon(catalog.EffectRow(ToxicVolatileSummon), source.Level) is { } summon
            // The row's count is 3; bounded because the death queue spawns until the count is reached.
            ? new(summon.Variety, Math.Min(summon.Count, 16)) : null;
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
        if (ToxicVolatilesOnDeath(player, source) is { } toxic)
            (definitions ??= []).Add(toxic);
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
                        owned: (childId, child) =>
                        {
                            // At admission: after the await the runner can be in another area.
                            if (variety.Id == ToxicVolatile)
                                InsectContacts.GetOrCreateValue(spawn.Instance).Fuses.Add(
                                    (childId, child, AreaTime(player) + ToxicVolatileFuseSeconds));
                            if (!mapBoss) child.SummonerId = spawn.Parent;
                            child.Aggro = true;
                            if (fractured || MapVolatileExplosion(variety.Id) is not null
                                || variety.Id == ToxicVolatile) child.NoRewards = true;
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

    // Some blasts (the insects' and the bandits' among them) carry their explosion damage under the secondary fire pair,
    // others under spell_minimum/maximum_base_{fire,cold,lightning} (client.db Stats rows 1476-1481). Pick the pair the
    // effect actually has, at its own type, so the blast hurts. The Toxic Volatile's has none of them, only spell chaos
    // (SuicideBlastDamage).
    static (DamageType Type, int Min, int Max) SuicideDamage(Dictionary<uint, int> stats) =>
        SuicideDamagePair(stats) is { } pair ? (pair.Type, pair.Min, pair.Max) : (DamageType.Fire, 0, 0);

    // The pair itself (null without one), so the client's stats of the blast carry the damage under the effect's keys.
    static (DamageType Type, uint MinKey, uint MaxKey, int Min, int Max)? SuicideDamagePair(Dictionary<uint, int> stats)
    {
        (DamageType Type, uint Min, uint Max)[] pairs =
        [
            (DamageType.Fire, Stat.SecondaryMinimumBaseFireDamage, Stat.SecondaryMaximumBaseFireDamage),
            (DamageType.Fire, Stat.SpellMinimumBaseFireDamage, Stat.SpellMaximumBaseFireDamage),
            (DamageType.Cold, Stat.SpellMinimumBaseColdDamage, Stat.SpellMaximumBaseColdDamage),
            (DamageType.Lightning, Stat.SpellMinimumBaseLightningDamage, Stat.SpellMaximumBaseLightningDamage),
            (DamageType.Physical, Stat.SecondaryMinimumBasePhysicalDamage, Stat.SecondaryMaximumBasePhysicalDamage),
        ];
        foreach (var (type, minKey, maxKey) in pairs)
        {
            int min = stats.GetValueOrDefault(minKey), max = stats.GetValueOrDefault(maxKey);
            if (max > 0) return (type, minKey, maxKey, min, max);
        }
        return null;
    }

    // Every blast effect a chaser or a low-life suicide monster uses: the action's client stats are built from it
    // (Monsters.cs ActionSkillStats), with the area and damage the server's blast uses.
    public static bool IsSuicideExplosionEffect(string? effectId) => effectId is EssenceInsectEffect or EssenceCrawlerEffect
        or SpawnKamikazeEffect or BanditKamikazeEffect or InsectKamikazeEffect or BetrayalZombieSuicideEffect
        or PyroSuicideEffect or PyroBlightBossSuicideEffect or BlightZombieSuicideEffect or BlightCorpseWheelSuicideEffect
        or HarvestSpitterSuicideEffect or BlightBanditSuicideEffect or BlightSpawnSuicideEffect
        or ToxicVolatileEffect;

    // The blast's damage before the monster's mods, for its attack and for the kit template an added chaser is rebuilt
    // from (Monsters.cs KitSource, TormentKits).
    static DamagePacket SuicideBlastDamage(Dictionary<uint, int> stats)
    {
        var (type, min, max) = SuicideDamage(stats);
        var damage = DamagePacket.Of(type, min, max);
        // The Toxic Volatile's burst is spell chaos damage alone (GrantedEffects 2706).
        damage = damage.Add(DamageType.Chaos, new(stats.GetValueOrDefault(Stat.SpellMinimumBaseChaosDamage),
            stats.GetValueOrDefault(Stat.SpellMaximumBaseChaosDamage)));
        int more = stats.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal);
        return more == 0 ? damage : damage.Scale(Math.Max(0, 1 + more / 100d));
    }

    public static MonsterAttack EssenceInsectAttack(Player player, byte level, ushort skillId, MonsterModEffects mods,
        string effectId = EssenceInsectEffect)
    {
        var (effect, stats) = EssenceInsectStats(player, level, effectId);
        int Get(uint k) => stats.GetValueOrDefault(k);
        // Its stat set names no plain spell damage (only per-power-charge lightning, and it holds no charges), so
        // the burst hits as an ordinary monster spell without one does (G): not a secondary hit, so spell block,
        // dodge, suppression and critical strikes apply.
        if (effectId == ConsumePhantasmEffect && Monsters.Find(ConsumePhantasmMap) is { } phantasm)
        {
            var (min, max) = Monsters.BaseDamage(phantasm, level) ?? (1, 1);
            return new(skillId, mods.CastSeconds(SkillsFor(player).CastTimeMs(effect) / 1000d), phantasm.AttackRange,
                mods.Hit(MonsterSpellBaseDamage(stats, min, max))) { Effect = effect, Spell = true };
        }
        var damage = SuicideBlastDamage(stats);
        double seconds = mods.CastSeconds(SkillsFor(player).CastTimeMs(effect) / 1000d);
        double reach = 6 * Math.Max(0, 1 + Get(Stat.SpellMaximumActionDistancePlusPct) / 100d);
        // The skill's own ailments ride on the blast, as on a kit attack (BossKits): Stenly's ignites.
        // A blast that carries its damage under spell_* keys is an ordinary spell hit (spell block, suppression and dodge
        // apply, as they did on main for the wheel and the spitter); only the secondary-damage pair makes it Secondary.
        // The Toxic Volatile's chaos-only blast has no pair, so it is an ordinary spell hit too.
        bool secondaryPair = SuicideDamagePair(stats)?.MinKey is uint pairKey
            && (pairKey == Stat.SecondaryMinimumBaseFireDamage || pairKey == Stat.SecondaryMinimumBasePhysicalDamage);
        return new(skillId, seconds, reach, mods.Hit(damage))
        {
            Effect = effect, Spell = true, Secondary = secondaryPair, Ailments = IncomingAilmentSettings(Get),
        };
    }

    public static IReadOnlyList<(uint, int)> EssenceInsectSkillStats(Player player, MonsterAttack attack,
        IReadOnlyList<(uint, int)> own, MonsterModEffects? effects = null, string effectId = EssenceInsectEffect)
    {
        var (_, raw) = EssenceInsectStats(player, 1, effectId);
        var stats = new Dictionary<uint, int>(raw);
        int Get(uint k) => stats.GetValueOrDefault(k) + (effects?[k] ?? 0);
        stats[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] = SkillArea.RadiusPercent(Get, spell: true);
        // The insects' burst is their secondary fire damage; the phantasm's is a spell hit with no such stats.
        if (effectId != ConsumePhantasmEffect)
        {
            if (SuicideDamagePair(raw) is { } pair)
            {
                stats[pair.MinKey] = (int)Math.Floor(attack.Damage[pair.Type].Min);
                stats[pair.MaxKey] = (int)Math.Floor(attack.Damage[pair.Type].Max);
            }
            if (attack.Damage[DamageType.Chaos] is { IsZero: false } chaos)
            {
                stats[Stat.SpellMinimumBaseChaosDamage] = (int)Math.Floor(chaos.Min);
                stats[Stat.SpellMaximumBaseChaosDamage] = (int)Math.Floor(chaos.Max);
            }
        }
        foreach (var (key, value) in own) stats[key] = value;
        return [.. stats.Select(s => (s.Key, s.Value))];
    }

    public static int EssenceInsectRadius(Player player, MonsterModEffects? effects = null, string effectId = EssenceInsectEffect)
    {
        var (effect, stats) = EssenceInsectStats(player, 1, effectId);
        int baseRadius = effectId == ConsumePhantasmEffect
            ? MonsterCombos.GuardSector(SkillsFor(player), effect).Int("__col6") : EssenceInsectBaseRadius;
        return SkillArea.Radius(baseRadius,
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
    sealed record EssenceInsectContact(uint Id, SpawnedMonster Monster, MonsterAttack Attack, int Action,
        Player Recipient, InstanceState RecipientInstance, uint KillerMinion);
    sealed class EssenceInsectContacts
    {
        public readonly List<EssenceInsectContact> Pending = [];
        // A module reload or a saved-area restore needs no new fuse: the unload ends the volatiles
        // (MonsterSummonCleanup, they carry a SummonerId) and summons are not saved.
        public readonly List<(uint Id, SpawnedMonster Monster, double At)> Fuses = [];
    }
    static readonly RuleTable<InstanceState, EssenceInsectContacts> InsectContacts = new();

    // killerMinion: the golem the monster ran at (its owner is the player), or 0 for the player itself.
    static void QueueEssenceInsectContactLocked(Player player, uint id, SpawnedMonster insect, MonsterAttack attack, int action,
        uint killerMinion = 0)
    {
        insect.BusyUntil = double.PositiveInfinity;
        InsectContacts.GetOrCreateValue(player.Instance).Pending.Add(
            new(id, insect, attack, action, player, player.Instance, killerMinion));
    }

    public static async Task TickEssenceInsectContacts(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)
            || player.Instance is not { } instance || !InsectContacts.TryGetValue(instance, out var contacts)) return;
        LightExpiredFusesLocked(player, contacts);
        if (contacts.Pending.Count == 0) return;
        EssenceInsectContact[] pending = [.. contacts.Pending];
        contacts.Pending.Clear();
        foreach (var contact in pending)
        {
            // player may have left during an earlier blast's awaits: the rest waits for whoever runs the area next.
            if (!IsStillIn(player, instance))
            {
                contacts.Pending.Add(contact);
                continue;
            }
            try
            {
                await ExplodeEssenceInsect(player, contact.Id, contact.Monster, contact.Attack, contact.Action,
                    contact.Recipient, contact.RecipientInstance, contact.KillerMinion);
            }
            // The contacts were all taken off the queue above: one failed blast must not strand the ones after it.
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} suicide blast 0x{contact.Id:x} failed: "
                    + GameServer.Core.Diagnostics.ServerLog.Describe(ex));
            }
            finally
            {
                // A death or a departure during an earlier burst retires the later ones' actions: free them whatever
                // their generation, or they are never due again.
                if (!contact.Monster.Dead && !contact.Monster.ScriptHeld
                    && double.IsPositiveInfinity(contact.Monster.BusyUntil)
                    && !contacts.Pending.Exists(p => p.Monster == contact.Monster))
                {
                    // AreaTime(player) is this area's time only while player is in it.
                    if (IsStillIn(player, instance)) contact.Monster.BusyUntil = AreaTime(player);
                    else contacts.Pending.Add(contact);
                }
            }
        }
    }

    static bool IsStillIn(Player player, InstanceState instance) =>
        !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance);

    // For the work left in an area after an await: if player left it, disconnected or can no longer run the area's work
    // (AreaAiPlayerCurrent: changing area, or their update loop retired) meanwhile, another player of that area takes it
    // over, with their clock and output guard. With nobody else able to, player keeps it while still in the area; false
    // when they are not.
    static bool StayInArea(ref Player player, InstanceState instance)
    {
        bool here = IsStillIn(player, instance);
        if (here && AreaAiPlayerCurrent(player, out _)) return true;
        foreach (var peer in instance?.PlayersExcept(player.Id) ?? [])
            if (IsStillIn(peer, instance!) && ContinueMonsterAction(ref player, peer)) return true;
        return here;
    }

    // The count after a death, when player may have left the area during the awaits before it. Its own method, so that a
    // peer's view taken over here ends with it.
    static async Task SendRemainingMonstersIn(Player player, InstanceState instance)
    {
        if (StayInArea(ref player, instance)) await SendRemainingMonsters(player);
    }

    // Turns this flow to recipient's own view, also from a peer's that StayInArea took: what follows is then sent and
    // guarded as recipient's, only under the current rules and while they are still in the area. With their update loop
    // retired there is no loop view to take: no area update context. Only for an async method of its own, which the view
    // ends with.
    static void UseOwnView(Player recipient, InstanceState instance)
    {
        if (recipient.PlayerUpdatesState is PlayerUpdatesState updates && PlayerUpdatesCurrent(recipient, updates))
        {
            UseAiView(recipient, updates);
            // The loop's own guard stays as it is: it does not end when recipient starts to leave the area.
            Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(recipient, updates) && IsStillIn(recipient, instance);
            return;
        }
        AreaUpdateContext.Value = null;
        Program.ProjectileOutputGuard.Value = () => CurrentGameRules && !recipient.RageRetired && IsStillIn(recipient, instance);
        Program.ActingPlayer.Value = recipient;
    }

    // The kill a blast grants, under the recipient's gate and in their own view, also while a peer runs the cleanup. Its
    // own method, so that the view taken here ends with it.
    static async Task CreditSuicideKill(Player recipient, InstanceState instance, uint id, SpawnedMonster insect,
        uint killerMinion)
    {
        UseOwnView(recipient, instance);
        using (ProjectileMutation(recipient, advance: false))
        {
            // A golem's kill is a kill by what its owner owns: marked before the kill is committed, as a golem's hit
            // kill is (CommitMinionHitLocked), so the rules that count such a kill as the owner's see it.
            if (killerMinion != 0) OwnedKillLocked(insect, 0);
            // The Vaal soul comes only with the kill: a blast that grants none gives none, as before.
            CollectVaalSoulAtDeathLocked(recipient, insect);
        }
        // The kill's rewards (experience, flask charges, on-kill effects, drops). A blast on a golem is its owner's minion
        // kill (the golem as the killer, as CommitAcceptedKillLocked credits the golem's own kills), not a personal kill.
        await MonsterKilledBy(recipient, id, insect, playerKill: killerMinion == 0, byHit: false, killerId: killerMinion);
    }

    // A volatile that reached nobody bursts where it is. Kept until it is dead: a frozen one bursts after the thaw.
    static void LightExpiredFusesLocked(Player player, EssenceInsectContacts contacts)
    {
        if (contacts.Fuses.Count == 0) return;
        double now = AreaTime(player);
        // No lambda: one over player would allocate its closure on every tick, with or without a fuse.
        for (int i = contacts.Fuses.Count - 1; i >= 0; i--)
        {
            var (id, monster, _) = contacts.Fuses[i];
            if (monster.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster))
                contacts.Fuses.RemoveAt(i);
        }
        foreach (var (id, monster, at) in contacts.Fuses)
            if (now >= at && monster.Attack is { } attack && !double.IsPositiveInfinity(monster.BusyUntil)
                && !monster.HasUnshownSwing)
                QueueEssenceInsectContactLocked(player, id, monster, attack, monster.ActionGeneration);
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
        // The explosion is the death skill, except where the object script also leaves a daemon
        // (the phantasm's ground).
        insect.DeathSkillsTriggered = !MonsterKits.HasDeathDaemon(varietyId);
        // grant_kill_to_target_when_exploding_self on the suicide skill: the player the monster exploded on gets the
        // kill's rewards as on an ordinary hit kill; without the stat, self-destruction earns none.
        int suicideEffect = SkillsFor(player).EffectRow(EssenceInsectEffectFor(insect));
        var suicideStats = suicideEffect < 0
            ? new Dictionary<uint, int>()
            : GolemData.Skill(SkillsFor(player), suicideEffect, insect.Level).Stats;
        insect.NoRewards |= suicideEffect < 0 || suicideStats.GetValueOrDefault(Stat.GrantKillToTargetWhenExplodingSelf) <= 0;
        insect.ActionGeneration++;
        insect.Walk.Teleport(at.X, at.Y, now);
        MonsterSoulEaterDeathLocked(player.Area, id, insect, AreaTime(player));
        int radius = MapVolatileExplosion(varietyId) is not null
            ? SkillArea.Radius(EssenceInsectBaseRadius, key => insect.Effects[key], spell: true)
            : EssenceInsectRadius(player, insect.Mods.Effects, EssenceInsectEffectFor(insect));
        if (LowLifeSuicideMarks.TryGetValue(insect, out var mark)) mark.Exploded = true;
        return new(player.Instance, at, radius);
    }

    public static bool InEssenceInsectBlast(EssenceInsectBlast blast, (int X, int Y) at) =>
        Math.Pow((double)at.X - blast.At.X, 2) + Math.Pow((double)at.Y - blast.At.Y, 2) <= (double)blast.Radius * blast.Radius;

    static async Task ExplodeEssenceInsect(Player player,
        uint id, SpawnedMonster insect, MonsterAttack attack, int action,
        Player recipient, InstanceState instance, uint killerMinion = 0)
    {
        EssenceInsectBlast? blast = null;
        // StayInArea below can change player: the credit is decided against the one the blast was sent through.
        var sender = player;
        if (!await SendMonsterAction(player, id, insect, action, () =>
        {
            blast = CommitEssenceInsectExplosionLocked(player, id, insect, action);
            return blast is null ? null : [.. InstanceProtocol.ActionEnded(id),
                .. InstanceEntities.StatsUpdate(id, [(Stat.HideMiniLifeBar, 1)]), .. InstanceProtocol.LifeUpdate(id, 0)];
        }, "Chasing monster detonates")) return;
        var accepted = blast!;
        // The blast's own area, not player.Instance: player may have left it while the action above was being sent.
        var members = accepted.Instance.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray();
        // One member's failed hit does not stop the others' hits or the kill credit after them.
        foreach (var member in members)
            try
            {
                StayInArea(ref player, accepted.Instance);
                await ArenaHazards.Hit(member, id, insect, attack, at => InEssenceInsectBlast(accepted, at),
                    () => CurrentGameWork && ReferenceEquals(member.Instance, accepted.Instance));
            }
            catch (Exception ex)
            {
                if (!member.Closed)
                    Console.WriteLine($"[gateway] {member.Connection.Remote} suicide blast 0x{id:x} hit failed: "
                        + GameServer.Core.Diagnostics.ServerLog.Describe(ex));
            }
        // The death skills run in the player's current area, so through a player still in the blast's one. A failure in
        // them does not stop the kill credit and the cleanup either; a cancellation is passed on after them.
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? cancelled = null;
        if (StayInArea(ref player, accepted.Instance))
            try
            {
                // The ground lies where the burst was, placed through whoever is still there.
                if (insect.Variety?.Id == ToxicVolatile)
                    await LeaveToxicCausticGround(player, id, insect, accepted.At);
                await MonsterKits.ExecuteDeathSkills(player, id, insect, accepted.At);
            }
            catch (OperationCanceledException ex)
            {
                cancelled = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} suicide death skills 0x{id:x} failed: "
                    + GameServer.Core.Diagnostics.ServerLog.Describe(ex));
            }
        // grant_kill_to_target_when_exploding_self: the player the monster exploded on (recipient) gets the kill (below).
        bool credited = !insect.NoRewards && IsStillIn(recipient, instance);
        // A peer credited with the kill is paid on its own connection (below); sender is paid here.
        bool peerCredited = credited && !ReferenceEquals(recipient, sender);
        // The death cleanup of a hit kill (Combat.cs), after the hits, which read the monster's buffs.
        // Through a player still in that area: a departed player's Area is another one.
        if (StayInArea(ref player, accepted.Instance))
            using (ProjectileMutation(player, advance: false))
            {
                insect.Aggro = false;
                CleanupDeadMonsterLocked(player.Area, id, insect, null);
                // A blast that gives no kill never reaches MonsterKilledBy: the corpse is still dealt with as a hit kill's.
                if (!credited)
                {
                    SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
                    ClearCorpseRarityLook(player, id, insect);
                    StopCorpseBlocking(player, id, insect);
                }
            }
        else
            // Nobody left to run it now: the area cleans up the body in its next frame.
            accepted.Instance?.World.Area.Defer(area =>
            {
                insect.Aggro = false;
                CleanupDeadMonsterLocked(area, id, insect, null);
                area.Stats.Set(id, Stat.HideMiniLifeBar, 1);
                area.Stats.Set(id, Stat.IsDead, 1);
                ClearCorpseRarityLook(area, id, insect);
                // StopCorpseBlocking's part that is the area's; its stop-blocking record has no player to go to.
                RememberCursedCorpse(area, id, insect);
            });
        // Not queued for the sender: a peer may be running because the sender's update loop retired, which drains no queue.
        if (credited && !peerCredited)
            await CreditSuicideKill(recipient, instance, id, insect, killerMinion);
        else if (credited)
            // Queued on the recipient's own connection; checked again when the queue drains, as the party shares are.
            recipient.KillShares.Enqueue(async _ =>
            {
                if (!IsStillIn(recipient, instance))
                    return;
                await CreditSuicideKill(recipient, instance, id, insect, killerMinion);
                await SendRemainingMonstersIn(recipient, instance);
            });
        await SendRemainingMonstersIn(player, accepted.Instance!);
        cancelled?.Throw();
    }

    static async Task LeaveToxicCausticGround(Player player, uint id, SpawnedMonster volatileCore, (int X, int Y) at)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, catalog.EffectRow(ToxicVolatileGround), volatileCore.Level)
            is not { } own) return;
        int Get(uint key) => own.GetValueOrDefault(key);
        if (GroundKindOf("CausticCloud", Get(Stat.GroundCausticArtVariation)) is not { } ground) return;
        // The row has no radius stat: the art's size under the skill's own area modifier, as other monster grounds.
        double radius = SkillArea.Radius((int)Math.Round(ground.ArtCells), Get, spell: true);
        double seconds = Get(Stat.BaseSkillEffectDuration) / 1000d;
        int damage = (int)Math.Round(
            volatileCore.Mods.Effects.OverTime(Get(Stat.BaseChaosDamageToDealPerMinute), DamageType.Chaos));
        if (damage <= 0) return;
        await PlaceHostileGround(player, id, ground,
            new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = damage }, at, radius, seconds);
    }
}
