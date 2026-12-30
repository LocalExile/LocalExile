using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    sealed record HolyArmamentTarget(uint Id, SpawnedMonster Monster);
    static readonly RuleTable<Player, Dictionary<ushort, HolyArmamentTarget>> HolyArmamentTargets = new();
    static readonly RuleTable<SpawnedMonster, object> HitMarkedMonsters = new();
    static readonly RuleTable<GameArea, object> IndexedHitMarkAreas = new();
    static readonly object HitMarkPresent = new();

    // The marks are connection state and can survive a Game module reload. Rebuild the weak lookups
    // once in the area's frame when the new module first touches the area.
    static void IndexExistingHitMarksLocked(Player player)
    {
        if (IndexedHitMarkAreas.TryGetValue(player.Area, out _)) return;
        Index(player);
        foreach (var peer in player.Frames.Players())
            if (!ReferenceEquals(peer, player) && ReferenceEquals(peer.Area, player.Area)) Index(peer);
        IndexedHitMarkAreas.AddOrUpdate(player.Area, HitMarkPresent);

        static void Index(Player owner)
        {
            foreach (var mark in owner.Summons.HitMarks.Values)
                HitMarkedMonsters.AddOrUpdate(mark.Monster, HitMarkPresent);
        }
    }

    static bool IsAbsolutionHitSpell(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "Absolution" or "AbsolutionAltX";

    static SummonCatalog.Definition? HitSummonDefinition(string? effect, MonsterRarity rarity = MonsterRarity.Normal) => effect switch
    {
        "Absolution" or "AbsolutionAltX" => new(effect, "Absolution", "Metadata/Monsters/TemplarJudge/AbsolutionTemplarJudge",
            Stat.BaseMaxNumberOfAbsolutionSentinels, 0),
        "DominatingBlow" or "DominatingBlowAltX" => new(effect, "Dominating" + rarity,
            "Metadata/Monsters/Axis/AxisEliteSoldierDominatingBlow", Stat.Of("base_max_number_of_dominated_" + rarity.ToString().ToLowerInvariant() + "_monsters"), 0),
        "HolyStrike" => new(effect, "HolyArmament", "Metadata/Monsters/AnimatedItem/HolyStrikeAnimatedWeapon",
            Stat.BaseHolyStrikeMaximumNumberOfAnimatedWeapons, Stat.HolyStrikeMaximumNumberOfAnimatedWeapons, Targetable: false),
        _ => null,
    };

    static void QueueHolyArmamentLocked(Player player, uint id, SpawnedMonster monster, ushort source)
    {
        if (!monster.Hostile || monster.Invulnerable || player.PlayerLife == 0
            || player.Area.Monsters.GetValueOrDefault(id) != monster || ActiveMainHand(player) is not { } weapon) return;
        var gem = SupportedSkill(player, source);
        if (!gem.RequirementsMet || SkillsFor(player).EffectId(gem.Effect) != "HolyStrike") return;
        HolyArmamentTargets.GetOrCreateValue(player)[source] = new(id, monster);
        player.Summons.HitSummons.Add(new(id, monster, source, gem.Effect, gem.SourceGem, false) { Weapon = weapon.Item });
    }

    static bool IsHolyArmamentTarget(Player player, GolemState.Golem fighter, uint id, SpawnedMonster monster) =>
        HolyArmamentTargets.TryGetValue(player, out var targets) && targets.GetValueOrDefault(fighter.Source) is { } target
            && target.Id == id && ReferenceEquals(target.Monster, monster);

    internal static void HitSummonsOnHitLocked(Player player, SpawnedMonster monster,
        IReadOnlyDictionary<uint, int>? skill, ushort source, double now, Random random, bool playerConsumesCorpse = true)
    {
        if (skill is null || GolemStat(skill, Stat.BaseMaxNumberOfAbsolutionSentinels) + GolemStat(skill, Stat.BaseMaxNumberOfDominatedNormalMonsters) <= 0
            || !monster.Hostile || player.PlayerLife == 0) return;
        var gem = SupportedSkill(player, source);
        var definition = HitSummonDefinition(SkillsFor(player).EffectId(gem.Effect));
        if (definition is null || !gem.RequirementsMet) return;
        if (definition.Family.StartsWith("Dominating", StringComparison.Ordinal)
            && (monster.Effects[Stat.CannotBeDominated] > 0 || monster.Effects[Stat.CannotBeConvertedOrDominated] > 0)) return;
        uint pairKey = 0;
        bool found = false;
        foreach (var entry in player.Area.Monsters)
            if (ReferenceEquals(entry.Value, monster)) { pairKey = entry.Key; found = true; break; }
        if (!found) return;
        bool absolution = definition.Family == "Absolution";
        bool rarityQualifies = monster.Rarity == MonsterRarity.Unique || absolution && monster.Rarity == MonsterRarity.Rare;
        if (rarityQualifies && random.Next(100) < GolemStat(skill,
                absolution ? Stat.AbsolutionBlastChanceToSummonOnHittingRareOrUniquePct : Stat.DominatingBlowChanceToSummonOnHittingUnqiuePct))
            player.Summons.HitSummons.Add(new(pairKey, monster, source, gem.Effect, gem.SourceGem, false));
        if (monster.Rarity == MonsterRarity.Unique) return;
        var playerStats = PlayerStatValues(player);
        double duration = SkillDurationModifiers.Seconds(GolemStat(skill, Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, n => GolemStat(skill, n));
        player.Summons.HitMarks[(pairKey, source)] = new(monster, source, gem.Effect, gem.SourceGem, now + duration)
            { PlayerConsumesCorpse = playerConsumesCorpse };
        player.Area.Buffs.Set(pairKey, new(absolution ? (ushort)1868 : (ushort)107, player.Id, source,
            U68: Buff.Seconds(duration)));
        HitMarkedMonsters.AddOrUpdate(monster, HitMarkPresent);
        if (monster.Dead || monster.Life == 0) HitSummonsOnDeathLocked(player, pairKey, monster, now);
    }

    static void HitSummonsOnDeathLocked(Player player, uint id, SpawnedMonster monster, double now)
    {
        HitMarkedMonsters.Remove(monster);
        QueueMarkedDeath(player, id, monster, now);
        foreach (var peer in player.Instance.PlayersExcept(player.Id))
            if (peer is { Closed: false, LeavingArea: false } other && ReferenceEquals(other.Instance, player.Instance))
                QueueMarkedDeath(other, id, monster, now);
    }

    static void QueueMarkedDeath(Player player, uint id, SpawnedMonster monster, double now)
    {
        if (player.Summons.HitMarks.Count == 0) return;
        foreach (var (key, mark) in player.Summons.HitMarks.Where(p => p.Key.Id == id).ToArray())
        {
            player.Summons.HitMarks.Remove(key);
            if (!ReferenceEquals(mark.Monster, monster) || now >= mark.Until || monster.Rarity == MonsterRarity.Unique) continue;
            player.Summons.HitSummons.Add(new(id, monster, mark.Source, mark.Effect, mark.Gem, true)
                { PlayerConsumesCorpse = mark.PlayerConsumesCorpse });
        }
    }

    internal static Task HitSummonsTick(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return Task.CompletedTask;
        IndexExistingHitMarksLocked(player);
        if (player.Summons.HitMarks.Count != 0)
            foreach (var (key, mark) in player.Summons.HitMarks.ToArray())
                if (now >= mark.Until || player.Area.Monsters.GetValueOrDefault(key.Id) != mark.Monster || player.PlayerLife == 0)
                {
                    player.Summons.HitMarks.Remove(key);
                    if (player.PlayerLife == 0 && player.Area.Monsters.GetValueOrDefault(key.Id) == mark.Monster && !mark.Monster.Dead)
                        player.Area.Buffs.Clear(key.Id, IsAbsolutionHitSpell(player, mark.Effect) ? (ushort)1868 : (ushort)107, player.Id);
                }
        if (player.Summons.HitSummons.Count == 0) return Task.CompletedTask;
        SummonedMinions.HitSummon[] pending = [.. player.Summons.HitSummons];
        player.Summons.HitSummons.Clear();
        return ApplyHitSummons(player, now, pending);
    }

    static async Task ApplyHitSummons(Player player, double now, SummonedMinions.HitSummon[] pending)
    {
        foreach (var request in pending)
        {
            var gem = SupportedSkill(player, request.Source);
            var definition = request.Kind switch
            {
                "Phantasm" => PhantasmDefinition(SkillsFor(player).EffectId(gem.Effect) ?? ""),
                LivingLightningFamily => LivingLightningDefinition(player, gem),
                _ => HitSummonDefinition(SkillsFor(player).EffectId(gem.Effect),
                    request.ConsumeCorpse ? request.Monster.Rarity : MonsterRarity.Normal),
            };
            bool livingLightning = request.Kind == LivingLightningFamily;
            bool MatchesSource(SupportedGem candidate) => request.WornGrant is { } grant
                ? candidate.WornGrant == grant
                : candidate.SourceGem is not null && request.Gem is not null
                    && ReferenceEquals(PlayerInventories.GemIdentity(candidate.SourceGem), PlayerInventories.GemIdentity(request.Gem));
            bool Current()
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                    || request.Weapon is null && player.Area.Monsters.GetValueOrDefault(request.Target) != request.Monster
                    || request.ConsumeCorpse && (!request.Monster.Dead || request.Monster.CorpseConsumed || request.Monster.Ailments.Shattered))
                    return false;
                var current = SupportedSkill(player, request.Source);
                return MatchesSource(current) && SameTriggerSource(gem, current)
                    && (request.Kind is not ("Phantasm" or LivingLightningFamily)
                        || request.Supports == SummonSupportStamp(current, livingLightning));
            }
            if (definition is null || gem.Effect != request.Effect || !MatchesSource(gem) || !gem.RequirementsMet) continue;
            if (!Current()) continue;
            if (!DarkMonarchAllows(definition.Family, StatSourceValues(player))) continue;
            var effectiveGem = definition.Family == LivingLightningFamily ? LivingLightningGem(player, gem) : gem;
            int limit = SummonLimit(player, definition, effectiveGem);
            if (limit <= 0) continue;
            var alive = player.Summons.Fighters.Values.Where(g => g.Definition.Kind == definition.Family && !g.Monster.Dead && g.Monster.Life > 0).ToArray();
            if (alive.Length >= limit && definition.Family == "Absolution")
            {
                var sameSource = alive.Where(g => g.Definition.Effect == gem.Effect && g.Source == request.Source).ToArray();
                if (sameSource.Length > 0)
                {
                    var refresh = sameSource.MinBy(g => player.Summons.Until[g.Id])!;
                    player.Summons.Until[refresh.Id] = now + SummonDuration(player, definition, gem);
                    SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.LivingSpectres) | (1UL << (int)SkillDynamicKey.VaalMinionRoster));
                    foreach (var minion in player.Minions.All.Where(m => m.Id == refresh.Id)) minion.Until = player.Summons.Until[refresh.Id];
                    refresh.Monster.Life = refresh.Monster.MaxLife;
                    player.Minions.OutputQueue.Add(new([], "Sentinel refreshed", refresh.Id, refresh.Monster, PlayerMinions.OutputKind.Life));
                    if (request.ConsumeCorpse) ConsumeHitSummonCorpseLocked(player, request);
                    continue;
                }
            }
            int copies = livingLightning
                ? Math.Clamp(GolemStat(effectiveGem.Stats, Stat.LivingLightningNumberOfMinionsToSpawn), 1, limit)
                : 1;
            for (int copy = 0; copy < copies && Current(); copy++)
            {
                uint id = await SummonFighterCore(player, request.Source, definition,
                    request.Monster.Walk.Position(now), current: Current, triggered: true,
                    playerConsumesCorpse: request.PlayerConsumesCorpse,
                    consumedCorpse: request.ConsumeCorpse ? request.Monster : null,
                    preparedEquipment: request.Weapon is { } weapon ? new(0, null, new() { [2] = weapon }) : null,
                    inheritedMods: definition.Family.StartsWith("Dominating", StringComparison.Ordinal) && request.ConsumeCorpse
                        ? MonsterModRolls.CreateWithHeld(request.Monster.Mods.Affixes.ToArray(),
                            request.Monster.Mods.NameWords,
                            request.Monster.Rarity, Math.Clamp(SkillsFor(player).PlayerLevelReq(gem.Effect, gem.Level), 1, 100)) : null,
                    rarity: definition.Family.StartsWith("Dominating", StringComparison.Ordinal) && request.ConsumeCorpse
                        ? request.Monster.Rarity : MonsterRarity.Normal);
                // The raise removes a corpse that was not created as one (SummonFighterCore); it is removed here only otherwise.
                if (id != 0 && request.ConsumeCorpse)
                    ConsumeHitSummonCorpseLocked(player, request, removedByRaise: !request.Monster.CreatedAsCorpse && request.Monster.ObjectId != 0);
            }
        }
    }

    static void ConsumeHitSummonCorpseLocked(Player player, SummonedMinions.HitSummon request, bool removedByRaise = false)
    {
        ConsumeSummonCorpseLocked(player, request.Monster, request.PlayerConsumesCorpse);
        if (removedByRaise) return;
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(request.Target), "Sentinel corpse consumed",
            WorldId: request.Target, RemovesObject: true));
    }
}
