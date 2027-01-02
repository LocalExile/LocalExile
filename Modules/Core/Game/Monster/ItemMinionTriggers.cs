using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string WolfKill = "SummonWolfOnKillUnique__1", WolfCritical = "SummonWolfOnCritUnique__1",
        SpiritKill = "SummonRagingSpiritOnKillUnique__1", SpiderKill = "SummonSpidersOnKillUnique__1",
        VolatileKill = "SummonVoidSphereOnKillUnique__1_", EssenceSpirits = "SpiritMinionEssence1",
        SoulwrestPhantasm = "TriggerSummonPhantasmOnCorpseConsumeUnique__1";

    static bool IsWolfKillMod(string modId) => modId is WolfKill or "SummonWolfOnKillUnique__1New"
        or "SummonWolfOnKillUnique__2_" or "JunMaster2WolfOnKill1" or "JunMasterWolfOnKill1_"
        or "JunMasterVeiledWolfOnKill___" or "VillageSummonWolfOnKillOld";

    static bool IsSpiritKillMod(string modId) => modId is SpiritKill or "VillageSummonRagingSpiritOnKill";

    static bool IsSoulwrestPhantasmMod(string modId) => modId is SoulwrestPhantasm or "VillageSummonPhantasmOnCorpseConsume";
    const string CompanionWolfEffect = "SummonSpectralWolfTriggered", CompanionTigerEffect = "SummonSpectralTiger";
    const string CleaveReaveWolf = "WeaponTreeSkillCleaveReave";
    const int SpiderCorpseRadius = 25;
    const string VoidSpawnFamily = "VoidSpawn";
    const double VoidSpawnInterval = 4;

    static readonly SummonCatalog.Definition ItemWolf = new("SummonSpectralWolf", "SpectralWolf",
        "Metadata/Monsters/Lion/SummonedSpectralWolf", Stat.NumberOfWolvesAllowed, 0);
    static readonly SummonCatalog.Definition CompanionWolf = ItemWolf with { Id = CompanionWolfEffect };
    static readonly SummonCatalog.Definition CompanionTiger = new(CompanionTigerEffect, "SpectralTiger",
        "Metadata/Monsters/SummonedTiger/SummonedTiger", Stat.NumberOfTigersAllowed, 0);

    static readonly SummonCatalog.Definition ItemSpirit = new("AshwakerSummonRagingSpiritOnKill", "RagingSpirit",
        "Metadata/Monsters/SummonedSkull/SummonedSkull", Stat.BaseNumberOfRagingSpiritsAllowed, Stat.Of("active_raging_spirit_count"),
        Follows: false, Targetable: false);
    static readonly SummonCatalog.Definition ItemSpider = new("RaiseSpiders", "Spider",
        "Metadata/Monsters/SummonedSpider/SummonedSpider", Stat.NumberOfSpiderMinionsAllowed, 0, Targetable: false);

    static readonly SummonCatalog.Definition ItemVoidSpawn = new("SummonVoidSpawn", VoidSpawnFamily,
        "Metadata/Monsters/ElderTentacle/ElderTentacleMinionLargePlayer", Stat.BaseNumberOfVoidSpawnsAllowed, Stat.NumberOfActiveVoidSpawn);

    const string SpectralSpiritFamily = "SpectralSpirit";
    static readonly SummonCatalog.Definition ItemSpectralSpirit = new("SpectralSpirits", SpectralSpiritFamily,
        "Metadata/Monsters/SummonedSkull/SpectralSummonedSkull", Stat.BaseNumberOfEssenceSpiritsAllowed,
        Stat.NumberOfActiveEssenceSpirits, Targetable: false);
    static readonly SummonCatalog.Definition ItemSoulwrestPhantasm = PhantasmDefinition("TriggeredSummonGhostOnKill");
    static readonly SummonCatalog.Definition ItemTauntingContraption = new("SummonTauntingContraption", "TauntingContraption",
        "Metadata/Monsters/TauntingContraption/TauntingContraption", 0, 0) { LimitWithoutStat = 1 };
    const string ArbalistFamily = "Arbalist";
    static readonly SummonCatalog.Definition ItemArbalist = new("SummonArbalists", ArbalistFamily,
        "Metadata/Monsters/LeagueExpedition/Arbalest/SummonedArbalest", Stat.BaseNumberOfArbalists, 0);
    const string CeaselessFleshFamily = "CeaselessFlesh";
    static readonly SummonCatalog.Definition ItemCeaselessFlesh = new("CeaselessFleshUnique", CeaselessFleshFamily,
        "Metadata/Monsters/RaisedZombies/RestlessDeadPlayerSummoned", Stat.BaseNumberOfRestlessDeadAllowed, 0);

    static SummonCatalog.Definition? TriggeredItemMinion(WornGrantedSkills.Grant grant) => grant.ModId switch
    {
        var m when (IsWolfKillMod(m) || m == WolfCritical) && grant.EffectId == ItemWolf.Id => ItemWolf,
        CleaveReaveWolf when grant.EffectId == CompanionWolfEffect => CompanionWolf,
        var m when IsSpiritKillMod(m) && grant.EffectId == ItemSpirit.Id => ItemSpirit,
        SpiderKill when grant.EffectId == ItemSpider.Id => ItemSpider,
        VolatileKill when grant.EffectId == ItemVolatileAnomaly.Id => ItemVolatileAnomaly,
        EssenceSpirits when grant.EffectId == ItemSpectralSpirit.Id => ItemSpectralSpirit,
        var m when IsSoulwrestPhantasmMod(m) && grant.EffectId == ItemSoulwrestPhantasm.Id => ItemSoulwrestPhantasm,
        ("GrantsSummonVoidSpawnUnique__1" or "DivergentGrantsSummonVoidSpawnUnique__1")
            when grant.EffectId == ItemVoidSpawn.Id => ItemVoidSpawn,
        _ when grant.EffectId == ItemTauntingContraption.Id => ItemTauntingContraption,
        ("GrantsSummonArbalistsSkillUnique__1_" or "DivergentGrantsSummonArbalistsSkillUnique__1_")
            when grant.EffectId == ItemArbalist.Id => ItemArbalist,
        "CeaselessFleshGrantedSkillUnique__1" when grant.EffectId == ItemCeaselessFlesh.Id => ItemCeaselessFlesh,
        _ => null,
    };

    sealed record ItemMinionTrigger(ushort Skill, WornGrantedSkills.Grant Grant,
        SummonCatalog.Definition Definition, (int X, int Y) From, int Epoch, GameServer.Modding.IModuleLifetime? Rules,
        PassiveGrantedSkills.Grant? Passive = null);

    sealed record EquippedItemMinionCache(
        IReadOnlyList<WornGrantedSkills.Grant> Grants,
        WornGrantedSkills.Grant CorpseWalk,
        bool HasKill, bool HasWolfCrit, bool HasFlask, bool HasCorpse,
        bool HasVoidSpawn, bool HasSpectralSpirit, bool HasArbalist, bool HasCeaselessFlesh);

    static readonly RuleTable<Player, Queue<ItemMinionTrigger>> WeaponMinionTriggers = new();
    static readonly RuleTable<Player, EquippedItemMinionCache> EquippedItemMinionCaches = new();

    static EquippedItemMinionCache EquippedItemMinionsOf(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player);
        if (EquippedItemMinionCaches.TryGetValue(player, out var cached) && ReferenceEquals(cached.Grants, worn))
            return cached;
        WornGrantedSkills.Grant corpseWalk = default;
        bool hasKill = false, hasWolfCrit = false, hasFlask = false, hasCorpse = false;
        bool hasVoidSpawn = false, hasSpectralSpirit = false, hasArbalist = false, hasCeaselessFlesh = false;
        for (int i = 0; i < worn.Count; i++)
        {
            var g = worn[i];
            if (corpseWalk.Host == 0 && g.EffectId == "CorpseWalk") corpseWalk = g;
            if (IsWolfKillMod(g.ModId) || IsSpiritKillMod(g.ModId) || g.ModId is SpiderKill or VolatileKill) hasKill = true;
            if (g.ModId == WolfCritical) hasWolfCrit = true;
            if (g.EffectId == ItemTauntingContraption.Id) hasFlask = true;
            var def = TriggeredItemMinion(g);
            if (def == ItemSoulwrestPhantasm) hasCorpse = true;
            else if (def == ItemVoidSpawn) hasVoidSpawn = true;
            else if (def == ItemSpectralSpirit) hasSpectralSpirit = true;
            else if (def == ItemArbalist) hasArbalist = true;
            else if (def == ItemCeaselessFlesh) hasCeaselessFlesh = true;
        }
        var built = new EquippedItemMinionCache(worn, corpseWalk, hasKill, hasWolfCrit, hasFlask, hasCorpse,
            hasVoidSpawn, hasSpectralSpirit, hasArbalist, hasCeaselessFlesh);
        EquippedItemMinionCaches.AddOrUpdate(player, built);
        return built;
    }

    static bool IsPassiveSpectralCompanion(string effect) => effect is CompanionWolfEffect or CompanionTigerEffect;

    static void SpectralCompanionsOnCriticalLocked(Player player, SpawnedMonster target, int sourceEffect,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        bool wolfPassive = stats.GetValueOrDefault(Stat.TriggerLevel20SummonSpectralWolfOnCrit) != 0;
        bool tigerPassive = stats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXSummonSpectralTigerOnCrit) > 0;
        string? attack = sourceEffect >= 0 ? SkillsFor(player).EffectId(sourceEffect) : null;
        bool weaponTree = CleaveAttack(attack) || IsReave(attack);
        if (!wolfPassive && !tigerPassive && !weaponTree) return;

        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!source.Active) continue;
            SummonCatalog.Definition definition;
            if (source.PassiveGrant is { EffectId: CompanionTigerEffect } && tigerPassive)
                definition = CompanionTiger;
            else if (source.PassiveGrant is { EffectId: CompanionWolfEffect } && wolfPassive
                || source.WornGrant is { ModId: CleaveReaveWolf, EffectId: CompanionWolfEffect } && weaponTree)
                definition = CompanionWolf;
            else continue;

            var gem = SupportedSkill(player, source.Id);
            if (!gem.RequirementsMet || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || SummonLimit(definition, gem.Stats, stats) <= 0
                || source.WornGrant is { ModId: CleaveReaveWolf }
                    && !RandomRolls.Chance(gem.Stats.GetValueOrDefault(Stat.ChanceToTriggerLevel20SummonSpectralWolfOnCritFromCleaveOrReavePct),
                        100, AreaRng(player))
                || !UseItemMinionCooldown(player, source.Id, gem, now)) continue;
            WeaponMinionTriggers.GetOrCreateValue(player).Enqueue(new(source.Id, source.WornGrant ?? default,
                definition, target.Walk.Position(now), player.ProjectileEpoch, CombatLifetime, source.PassiveGrant));
        }
    }

    static (uint Id, SpawnedMonster Corpse)[] SpiderCorpses(Player player, (int X, int Y) from, double now, int count)
    {
        var nearby = new List<(uint Id, SpawnedMonster Corpse)>();
        MonsterSkills.CollectCorpsesNear(player.Area, from, SpiderCorpseRadius, now, nearby);
        if (nearby.Count == 0) return [];
        var matches = new List<(uint Id, SpawnedMonster Corpse, double Distance)>(nearby.Count);
        for (int i = 0; i < nearby.Count; i++)
        {
            var (id, corpse) = nearby[i];
            if (!IsCorpse(corpse) || corpse.Ailments.Shattered) continue;
            double d = Dist(corpse.Walk.Position(now), from);
            if (d <= SpiderCorpseRadius) matches.Add((id, corpse, d));
        }
        if (matches.Count == 0) return [];
        matches.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
        int take = Math.Min(count, matches.Count);
        var result = new (uint Id, SpawnedMonster Corpse)[take];
        for (int i = 0; i < take; i++) result[i] = (matches[i].Id, matches[i].Corpse);
        return result;
    }

    public static void ItemMinionsOnKill(KillContext kill)
    {
        var player = kill.Player;
        if (!kill.PlayerKill || !kill.Monster.Hostile || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !EquippedItemMinionsOf(player).HasKill) return;
        double now = AreaTime(player);
        foreach (var skill in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, skill.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant
                || !(IsWolfKillMod(grant.ModId) || IsSpiritKillMod(grant.ModId) || grant.ModId is SpiderKill or VolatileKill)
                || TriggeredItemMinion(grant) is not { } definition) continue;
            bool volatileAnomaly = definition == ItemVolatileAnomaly;
            int chance = GolemStat(gem.Stats, volatileAnomaly ? Stat.ChanceToCastOnKillPct : Stat.ChanceToCastOnKillPctTargetSelf);
            if (chance <= 0 && IsWolfKillMod(grant.ModId))
                chance = 10;
            if (!RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
            ItemMinionTrigger trigger = new(skill.Id, grant, definition, volatileAnomaly ? kill.At : player.Walk.Position(now),
                player.ProjectileEpoch, CombatLifetime);
            kill.Later(() => FireItemMinionTrigger(player, trigger, now));
        }
    }

    static void ItemMinionsOnWeaponCriticalLocked(Player player, Item? weapon, SpawnedMonster target, double now)
    {
        if (weapon is null || !target.Hostile || player.PlayerLife == 0 || !EquippedItemMinionsOf(player).HasWolfCrit) return;
        var equipment = ItemsOf(player).EquipmentSnapshot();
        int chance = ItemModStats.LocalValue(weapon, ItemsFor(player).Mods, Stat.LocalUseSkillOnCritPct);
        if (chance <= 0 || !equipment.Any(e => ReferenceEquals(e.Item.Item, weapon))) return;
        var host = equipment.First(e => ReferenceEquals(e.Item.Item, weapon)).Item.Id;
        if (!AllWornGrantedSkillsOf(player, equipment).Any(grant => grant.Host == host && grant.ModId == WolfCritical)) return;
        foreach (var row in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, row.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant || grant.Host != host || grant.ModId != WolfCritical
                || TriggeredItemMinion(grant) is not { } definition) continue;
            if (RandomRolls.Chance(chance, 100, AreaRng(player)))
                WeaponMinionTriggers.GetOrCreateValue(player).Enqueue(new(row.Id, grant, definition,
                    target.Walk.Position(now), player.ProjectileEpoch, CombatLifetime));
            return;
        }
    }

    sealed record VoidSpawnIntervalState(WornGrantedSkills.Grant Grant, int Epoch, double Next);
    static readonly RuleTable<Player, VoidSpawnIntervalState> VoidSpawnTimers = new();
    static readonly RuleTable<Player, VoidSpawnIntervalState> CeaselessFleshTimers = new();

    static Dictionary<uint, int> SummonOwnStats(Player player, string family, SupportedGem gem)
    {
        var stats = new Dictionary<uint, int>(gem.Stats);
        if (family != ArbalistFamily || gem.WornGrant is not { } grant
            || ItemsOf(player).EquipmentSnapshot().FirstOrDefault(entry => entry.Item.Id == grant.Host).Item is not { } boots)
            return stats;
        var modifiers = PlainItemSum(boots.Item, ItemsFor(player).Mods);
        foreach (uint stat in (uint[])[Stat.SummonArbalistAttackSpeedPlusPct, Stat.SummonArbalistNumberOfAdditionalProjectiles])
            if (modifiers.TryGetValue(stat, out int value)) stats[stat] = value;
        return stats;
    }

    // S-435: SummonTauntingContraption triggered on flask use.
    internal static int TriggerTauntingContraptionOnFlaskUseLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !EquippedItemMinionsOf(player).HasFlask)
            return 0;

        int triggered = 0;
        foreach (var row in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, row.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant
                || TriggeredItemMinion(grant) != ItemTauntingContraption
                || GemSkillInstanceDisabled(player, gem.Effect, row.Id, triggered: true) is not null)
                continue;
            int chance = GolemStat(gem.Stats, Stat.CastOnFlaskUsePct);
            if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))
                || !UseItemMinionCooldown(player, row.Id, gem, now))
                continue;
            WeaponMinionTriggers.GetOrCreateValue(player).Enqueue(new(row.Id, grant, ItemTauntingContraption,
                NextToPlayer(player), player.ProjectileEpoch, CombatLifetime));
            triggered++;
        }
        return triggered;
    }

    static void QueueSoulwrestPhantasmLocked(Player player, SpawnedMonster corpse, double now)
    {
        if (player.PlayerLife == 0 || !EquippedItemMinionsOf(player).HasCorpse)
            return;
        foreach (var row in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, row.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant || TriggeredItemMinion(grant) != ItemSoulwrestPhantasm)
                continue;
            if (RandomRolls.Chance(GolemStat(gem.Stats, Stat.TriggerOnCorpseConsumePctChance), 100, AreaRng(player)))
                WeaponMinionTriggers.GetOrCreateValue(player).Enqueue(new(row.Id, grant, ItemSoulwrestPhantasm,
                    corpse.Walk.Position(now), player.ProjectileEpoch, CombatLifetime));
        }
    }

    static async Task TickEquippedItemMinions(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.Paused) return;
        var cache = EquippedItemMinionsOf(player);
        var corpseWalk = cache.CorpseWalk;
        if (corpseWalk.Host != 0 || CorpseWalks.TryGetValue(player, out _))
            await TickCorpseWalk(player, corpseWalk, now);
        TickItemWalkTriggersLocked(player, now);
        bool maySummonVoid = cache.HasVoidSpawn;
        bool maySummonSpectral = cache.HasSpectralSpirit;
        bool maySummonArbalists = cache.HasArbalist;
        bool maySummonCeaseless = cache.HasCeaselessFlesh;
        if (!maySummonVoid && !maySummonSpectral && !maySummonArbalists && !maySummonCeaseless
            && !VoidSpawnTimers.TryGetValue(player, out _) && !CeaselessFleshTimers.TryGetValue(player, out _))
            return;
        ItemMinionTrigger? voidSpawn, ceaselessSpawn;
        bool spectralSpirits;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            if (player.PlayerLife == 0 || InTown(player))
            {
                VoidSpawnTimers.Remove(player);
                CeaselessFleshTimers.Remove(player);
                return;
            }
            if (maySummonVoid)
                voidSpawn = AdvanceVoidSpawnTimerLocked(player, now);
            else
            {
                VoidSpawnTimers.Remove(player);
                voidSpawn = null;
            }
            if (maySummonCeaseless)
                ceaselessSpawn = AdvanceCeaselessFleshTimerLocked(player, now);
            else
            {
                CeaselessFleshTimers.Remove(player);
                ceaselessSpawn = null;
            }
            spectralSpirits = maySummonSpectral && DarkMonarchAllows(SpectralSpiritFamily, StatSourceValues(player));
        }
        if (voidSpawn is not null) await FireItemMinionTrigger(player, voidSpawn, now);
        if (ceaselessSpawn is not null) await FireItemMinionTrigger(player, ceaselessSpawn, now);
        if (maySummonArbalists)
        {
            foreach (var row in GemSkillEffects(player))
            {
                ItemMinionTrigger trigger;
                int limit, active;
                using (ProjectileMutation(player, advance: false))
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
                    var gem = SupportedSkill(player, row.Id);
                    if (!gem.RequirementsMet || gem.WornGrant is not { } grant || TriggeredItemMinion(grant) != ItemArbalist) continue;
                    limit = SummonLimit(player, ItemArbalist, gem);
                    active = player.Summons.Fighters.Values.Count(fighter => fighter.Definition.Kind == ArbalistFamily
                        && fighter.Source == row.Id && GolemCurrent(player, fighter) && !fighter.Monster.Dead && fighter.Monster.Life > 0);
                    trigger = new(row.Id, grant, ItemArbalist, NextToPlayer(player), player.ProjectileEpoch, CombatLifetime);
                }
                for (int i = active; i < limit; i++)
                    if (!await FireItemMinionTrigger(player, trigger, now)) break;
            }
        }
        if (!spectralSpirits) return;
        foreach (var row in GemSkillEffects(player))
        {
            ItemMinionTrigger trigger;
            int limit, active;
            using (ProjectileMutation(player, advance: false))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
                var gem = SupportedSkill(player, row.Id);
                if (!gem.RequirementsMet || gem.WornGrant is not { } grant || TriggeredItemMinion(grant) != ItemSpectralSpirit) continue;
                limit = GolemStat(gem.Stats, Stat.NumberOfMonstersToSummon);
                active = player.Summons.Fighters.Values.Count(fighter => fighter.Definition.Kind == SpectralSpiritFamily
                    && fighter.Source == row.Id && GolemCurrent(player, fighter) && !fighter.Monster.Dead && fighter.Monster.Life > 0);
                trigger = new(row.Id, grant, ItemSpectralSpirit, NextToPlayer(player), player.ProjectileEpoch, CombatLifetime);
            }
            for (int i = active; i < limit; i++)
                if (!await FireItemMinionTrigger(player, trigger, now)) break;
        }
    }

    static ItemMinionTrigger? AdvanceVoidSpawnTimerLocked(Player player, double now)
    {
        foreach (var skill in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, skill.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant || TriggeredItemMinion(grant) != ItemVoidSpawn) continue;
            if (!VoidSpawnTimers.TryGetValue(player, out var timer) || timer.Grant != grant || timer.Epoch != player.ProjectileEpoch)
            {
                VoidSpawnTimers.AddOrUpdate(player, new(grant, player.ProjectileEpoch, now + VoidSpawnInterval));
                return null;
            }
            if (now < timer.Next) return null;
            double elapsedTicks = 1 + Math.Floor((now - timer.Next) / VoidSpawnInterval);
            VoidSpawnTimers.AddOrUpdate(player, timer with { Next = timer.Next + elapsedTicks * VoidSpawnInterval });
            return new(skill.Id, grant, ItemVoidSpawn, player.Walk.Position(now), player.ProjectileEpoch, CombatLifetime);
        }
        VoidSpawnTimers.Remove(player);
        return null;
    }

    static ItemMinionTrigger? AdvanceCeaselessFleshTimerLocked(Player player, double now)
    {
        double interval = player.PlayerLife * 2 <= player.Pools.Life ? 2.0 : 4.0;
        foreach (var skill in GemSkillEffects(player))
        {
            var gem = SupportedSkill(player, skill.Id);
            if (!gem.RequirementsMet || gem.WornGrant is not { } grant || TriggeredItemMinion(grant) != ItemCeaselessFlesh) continue;
            if (!CeaselessFleshTimers.TryGetValue(player, out var timer) || timer.Grant != grant || timer.Epoch != player.ProjectileEpoch)
            {
                CeaselessFleshTimers.AddOrUpdate(player, new(grant, player.ProjectileEpoch, now + interval));
                return null;
            }
            if (now < timer.Next) return null;
            CeaselessFleshTimers.AddOrUpdate(player, timer with { Next = now + interval });
            return new(skill.Id, grant, ItemCeaselessFlesh, NextToPlayer(player), player.ProjectileEpoch, CombatLifetime);
        }
        CeaselessFleshTimers.Remove(player);
        return null;
    }

    static async Task TickWeaponMinionTriggers(Player player, double now)
    {
        if (player.Paused || !WeaponMinionTriggers.TryGetValue(player, out _)) return;
        ItemMinionTrigger[] pending;
        using (ProjectileMutation(player, advance: false))
        {
            if (!WeaponMinionTriggers.TryGetValue(player, out var triggers) || player.Paused) return;
            pending = triggers.ToArray();
            WeaponMinionTriggers.Remove(player);
        }
        foreach (var trigger in pending) await FireItemMinionTrigger(player, trigger, now);
    }

    static async Task<bool> FireItemMinionTrigger(Player player, ItemMinionTrigger trigger, double now)
    {
        if (player.Frames.Running && !player.Area.Owned)
            return await player.Frames.Run(() => FireItemMinionTrigger(player, trigger, now));

        var definition = trigger.Definition;
        bool refreshes = definition.Family is "SpectralWolf" or "SpectralTiger";
        bool AtCap() => player.Summons.Fighters.Values.Count(fighter => fighter.Definition.Kind == definition.Family
            && !fighter.Monster.Dead && fighter.Monster.Life > 0 && GolemCurrent(player, fighter))
            >= SummonLimit(player, definition, SupportedSkill(player, trigger.Skill));
        bool Current() => CurrentGameWork && ReferenceEquals(trigger.Rules, CombatLifetime)
            && player.ProjectileActive(trigger.Epoch) && !player.Paused && player.PlayerLife > 0
            && SupportedSkill(player, trigger.Skill) is { RequirementsMet: true } gem
            && (trigger.Passive is { } passive
                ? CurrentPlayerSkillSourceLocked(player, trigger.Skill) is { Active: true } source && source.PassiveGrant == passive
                : gem.WornGrant is { } grant && grant == trigger.Grant);
        (uint Id, SpawnedMonster Corpse)[] corpses = [];
        int remaining = 0;
        using (ProjectileMutation(player))
        {
            if (!Current()) return false;
            var gem = SupportedSkill(player, trigger.Skill);
            if (GemSkillInstanceDisabled(player, gem.Effect, trigger.Skill, triggered: true) is not null) return false;
            int limit = SummonLimit(player, definition, gem);
            if (limit <= 0) return false;
            if (definition == ItemVolatileAnomaly && !UseItemMinionCooldown(player, trigger.Skill, gem, now)) return false;
            if (refreshes || definition == ItemVoidSpawn || definition == ItemSpider)
            {
                var active = player.Summons.Fighters.Values.Where(f => f.Definition.Kind == definition.Family
                    && !f.Monster.Dead && f.Monster.Life > 0 && GolemCurrent(player, f)).ToArray();
                if (refreshes && active.Length >= limit)
                {
                    // A passive grant must not extend the lifetime of a different item's summon at the family cap.
                    var fighter = active.Where(f => f.Source == trigger.Skill).MinBy(f => player.Summons.Until[f.Id]);
                    if (fighter is null) return false;
                    double until = now + SummonDuration(player, definition, gem);
                    player.Summons.Until[fighter.Id] = until;
                    foreach (var minion in player.Minions.All.Where(m => m.Id == fighter.Id)) minion.Until = until;
                    fighter.Monster.Life = fighter.Monster.MaxLife;
                    player.Minions.OutputQueue.Add(new([], "spectral companion refreshed", fighter.Id, fighter.Monster,
                        PlayerMinions.OutputKind.Life));
                    return true;
                }
                remaining = limit - active.Length;
                if (definition == ItemVoidSpawn && remaining <= 0) return false;
                if (definition == ItemSpider)
                {
                    if (remaining <= 0) return false;
                    corpses = SpiderCorpses(player, trigger.From, now, (remaining + 1) / 2);
                    if (corpses.Length == 0 || !UseItemMinionCooldown(player, trigger.Skill, gem, now)) return false;
                }
            }
        }

        if (definition != ItemSpider)
        {
            bool requireVacancy = refreshes || definition == ItemVoidSpawn || definition == ItemSpectralSpirit;
            return await SummonFighterCore(player, trigger.Skill, definition, trigger.From,
                current: () => Current() && (!requireVacancy || !AtCap()), triggered: true) != 0;
        }

        int planned = remaining;
        foreach (var (id, corpse) in corpses)
        {
            if (!Current() || remaining <= 0) break;
            bool CurrentCorpse() => Current() && !AtCap() && IsCorpse(corpse)
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse);
            if (!CurrentCorpse()) continue;
            var at = corpse.Walk.Position(now);
            uint first = await SummonFighterCore(player, trigger.Skill, definition, at, current: CurrentCorpse,
                triggered: true, consumedCorpse: corpse);
            if (first == 0) continue;
            if (--remaining > 0 && await SummonFighterCore(player, trigger.Skill, definition, at,
                    current: () => Current() && !AtCap(), triggered: true) != 0) remaining--;
        }
        return remaining < planned;
    }

    static bool UseItemMinionCooldown(Player player, ushort skill, SupportedGem gem, double now)
    {
        if (CooldownForSkill(player, skill) is not { } cooldown) return true;
        int key = CooldownKey(player, gem.Effect, skill);
        var state = CooldownStateLocked(player, key, cooldown, now);
        if (!state.TryUse(now, cooldown)) return false;
        player.SkillReadyAt[key] = now + state.RemainingSeconds;
        state.ConfirmNativeUse(state.UseVersion, skill, synchronizeProgress: true);
        return true;
    }

    public static Dictionary<uint, int> ItemMinionStatSources(Player player, Dictionary<uint, int> sources)
    {
        if (player.Summons.Fighters.Count == 0) return sources;
        int voidSpawns = 0;
        double now = AreaTime(player), expires = double.PositiveInfinity;
        foreach (var fighter in player.Summons.Fighters.Values)
        {
            if (fighter.Definition.Kind is not ("SpectralWolf" or "SpectralTiger" or "Spider" or "Spectre" or VoidSpawnFamily) || !GolemCurrent(player, fighter)
                || fighter.Monster.Dead || fighter.Monster.Life == 0
                || !player.Summons.Until.TryGetValue(fighter.Id, out double until) || now >= until) continue;
            expires = Math.Min(expires, until);
            if (fighter.Definition.Kind == "Spectre") AddSpectreOwnerBenefits(player, sources, fighter);
            else if (fighter.Definition.Kind == VoidSpawnFamily) voidSpawns++;
            else if (fighter.Definition.Kind == "SpectralWolf")
            {
                Add(Stat.SpectralWolfGrantsAttackMinimumAddedPhysicalDamage, Stat.AttackMinimumAddedPhysicalDamage, fighter);
                Add(Stat.SpectralWolfGrantsAttackMaximumAddedPhysicalDamage, Stat.AttackMaximumAddedPhysicalDamage, fighter);
            }
            else if (fighter.Definition.Kind == "SpectralTiger")
            {
                Add(Stat.SpectralTigerGrantsCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPct, fighter);
                Add(Stat.SpectralTigerGrantsAttackAndCastSpeedPlusPct, Stat.AttackSpeedPlusPct, fighter);
                Add(Stat.SpectralTigerGrantsAttackAndCastSpeedPlusPct, Stat.CastSpeedPlusPct, fighter);
            }
            else
            {
                Add(Stat.SummonedSpiderGrantsAttackSpeedPlusPct, Stat.AttackSpeedPlusPct, fighter);
                Add(Stat.SummonedSpiderGrantsPoisonDamagePlusPct, Stat.BasePoisonDamagePlusPct, fighter);
            }
        }
        if (double.IsFinite(expires)) StatsChangeAt(expires, () => AreaTime(player));
        if (voidSpawns > 0)
        {
            long extraChaos = (long)voidSpawns * sources.GetValueOrDefault(Stat.NonChaosDamagePctToAddAsChaosDamagePerVoidSpawn);
            if (extraChaos != 0) sources[Stat.NonChaosDamageToAddAsChaosDamagePct] =
                ActorScale.Saturate(sources.GetValueOrDefault(Stat.NonChaosDamageToAddAsChaosDamagePct) + extraChaos);
        }
        return sources;

        void Add(uint input, uint stat, GolemState.Golem fighter)
        {
            if (GolemStat(fighter.Own, input) is int value and not 0)
                sources[stat] = ActorScale.Saturate((long)sources.GetValueOrDefault(stat) + value);
        }
    }
}
