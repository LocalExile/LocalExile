using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

internal static class VoidstoneRewards
{
    // The native assets establish eligibility and possible bonuses, but do not export the server's base odds.
    const int MavenChiselBaseChancePct = 5;
    const int AstrolabeBaseChancePermyriad = 200;
    const int ExceptionalSupportChancePermyriad = 50;
    const int MemoryStrandsChancePct = 2;

    const string OriginatorKey = "Atlas.OriginatorDevice";
    const string Mastermind = "BetrayalMastermindFight";

    static bool Temple(string id) => id.StartsWith("Incursion_Temple", StringComparison.Ordinal);

    // AtlasNode 159 and 164 are device recipes, outside normal map influence. The Chronicle can
    // change its level bracket later in MapOpening, so keep this snapshot with the run, not its mods.
    internal static void DeviceOpening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening
            || opening.Area.Id != Mastermind && !Temple(opening.Area.Id)) return;
        var content = opening.ContentData?.ToDictionary() ?? [];
        content[OriginatorKey] = (global::Game.SocketedVoidstoneMask(request.Player) & (1 << 3)) != 0 ? "1" : "0";
        request.Opening = opening with { ContentData = content };
    }

    // Alva can also open a Temple directly, without MapOpening. Capture the owner's stone once
    // at creation, even if the first player inside is a guest. The instance survives a reload.
    internal static Task TempleCreated(AreaPopulated area)
    {
        var p = area.Player;
        if (global::Game.MapRunOf(p) is not { } run || !Temple(run.Area.Id)
            || run.ContentData?.ContainsKey(OriginatorKey) == true || p.Instance.ContentState.ContainsKey(OriginatorKey))
            return Task.CompletedTask;
        var stash = string.Equals(run.Owner, CharacterName(p), StringComparison.OrdinalIgnoreCase)
            ? global::Game.PersonalStashOf(p)
            : AccountStash.For(AccountStash.Key(CharacterSaves.AccountOf(run.Owner) ?? run.Owner, p.Character.League), ItemsFor(p));
        int mask = MapBossFights.CachedVoidstoneMask(stash, ItemsFor(p));
        p.Instance.ContentState.TryAdd(OriginatorKey, (mask & (1 << 3)) != 0 ? "1" : "0");
        return Task.CompletedTask;
    }

    // These boss pools already roll their exceptional gems independently. Guard their
    // delivery without removing another source's reward or rolling a second copy.
    static void FilterExceptionalGems(DropRoll roll, bool originator)
    {
        if (!DropDataProvider.Default.Current.BossPoolsOrEmpty.TryGetValue(roll.Monster.VarietyId, out var pool)) return;
        var items = ItemsFor(roll.Player);
        var rules = LeagueFor(roll.Player).Rules;
        foreach (var row in pool)
        {
            if (!row.Enabled || row.WeightOrChance <= 0 || row.ItemKind != "gem" || row.PoolGroup != "independent"
                || items.ById(row.ItemId) is not { } gem || items.Gem(gem) is not { IsExceptional: true } exceptional) continue;
            if (originator && gem.Supported && gem.DropLevel <= roll.Monster.Level && rules.AllowsGemBase(gem.Id)
                && exceptional.Variants is [{ Creatable: true, Effect: var effect }, ..]
                && ClientTables.TableOrEmpty("GrantedEffects").Row(effect)?.TextOrNull("Id") is { } id
                && rules.AllowsGemEffect(id)) continue;
            roll.ExcludeBossReward(gem.Id);
        }
    }

    // Only these encounter bosses. No map completion credit, final-map chance bonuses, Memory
    // rewards or Maven chisels. An in-map Trialmaster leaves the map's own boss roll intact.
    static void Encounter(DropRoll roll, Random random)
    {
        var p = roll.Player;
        var run = global::Game.MapRunOf(p);
        if (DropDataProvider.Default.Current.Bosses.TryGetValue(roll.Monster.VarietyId, out var boss)
            && boss.AreaId is { } area && AtlasProgress.OfArea(area) is { IsNightmareMap: true } node
            && node.FinalBosses.Contains(boss.BossId))
        {
            FilterExceptionalGems(roll, run is { Atlas: true, Area.Tier: > 0 } && run.Area.Id == area
                && !ValdoMaps.InValdoMap(p) && run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards));
            return;
        }
        bool catarina = roll.Monster.VarietyId == "Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2";
        if (run is null || catarina && run.Area.Id != Mastermind)
        {
            if (catarina) FilterExceptionalGems(roll, false);
            return;
        }
        bool originator;
        if (catarina
            || (Temple(run.Area.Id) && roll.Monster.VarietyId == "Metadata/Monsters/LeagueIncursion/VaalSaucerBoss"))
            originator = (run.ContentData?.GetValueOrDefault(OriginatorKey)
                ?? p.Instance.ContentState.GetValueOrDefault(OriginatorKey)) == "1";
        // The Tower and in-map trial share a boss. Consult the reward registry for
        // its home area. The Tower itself has no map Voidstone bonuses.
        else if (boss?.AreaId is "MapWorldsUltimatumBossArena" && run.Area.Id != boss.AreaId
            && run is { Atlas: true, Area.Tier: > 0 } && !ValdoMaps.InValdoMap(p))
            originator = run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards);
        else return;

        if (catarina) FilterExceptionalGems(roll, originator);
        if (!originator || Shaped(run)) return;
        // Placement runs for committed kills only. Loot previews must not spend the area's roll.
        roll.AddPlacing(drops =>
        {
            if (!roll.Cancel && p.Instance.ContentState.TryAdd("Atlas.OriginatorEncounterRolled", "1")
                && random.Next(10000) < AstrolabeBaseChancePermyriad
                && DropsFor(p).RewardPoolDrop("mirage_astrolabes", roll.Monster.Level, random) is { } reward)
                drops.Add(reward);
        });
    }

    static bool Shaped(MapDevice.Run run) => run.ContentData?.ContainsKey("atlas.shapedQuadrant") == true
        || run.Mods.Get(Stat.AstrolabeEnabledMap) > 0;

    internal static void Equipment(DropRoll roll)
    {
        var player = roll.Player;
        if (roll.Monster.Rarity == MonsterRarity.Unique) Encounter(roll, global::Game.AreaRng(player));
        if (global::Game.MapRunOf(player) is not { Atlas: true, Area.Tier: > 0 } run
            || AtlasProgress.OfArea(run.Area.Id) is not { IsNormalMap: true, RequiresSpecificItem: false }
            || ValdoMaps.InValdoMap(player)
            || !(run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards)
                || player.Character.LeagueQuestFlags.Contains(MemoryTears.LqfDreadDefeated))) return;
        var mods = global::Game.MapModsOf(player) ?? run.Mods;
        double chancePct = OriginatorStrandDrops.ChancePct(MemoryStrandsChancePct, mods, player);
        int lucky = mods.Get(Stat.MapZanaInfluenceEquipmentItemLuckyChancePct);
        roll.RollStrands ??= random => random.NextDouble() * 100 < chancePct ? global::Game.RollMemoryStrands(random, lucky) : (byte)0;
        roll.Changes.Add((drop, random) =>
            !drop.StrandsRolled && drop.Item.MemoryStrands == 0 && OriginatorStrandDrops.Eligible(drop)
                ? [drop with { Item = drop.Item with { MemoryStrands = roll.RollStrands(random) }, StrandsRolled = true }]
                : [drop]);
    }

    internal static async Task FinalBoss(Player player, MonsterInfo monster, AtlasProgress.Node node, bool witnessed)
    {
        if (!node.IsNormalMap || node.RequiresSpecificItem
            || global::Game.MapRunOf(player) is not { Atlas: true, Area.Tier: > 0 } run
            || Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        bool ceremonial = witnessed && run.Mods.ContentFlags.Contains(MapInfluence.CeremonialVoidstoneRewards);
        bool originator = run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards);
        if ((!ceremonial && !originator) || !player.Instance.ContentState.TryAdd("Atlas.VoidstoneBossRewards", "1")) return;

        var catalog = ItemsFor(player);
        var random = global::Game.AreaRng(player);
        var mods = global::Game.MapModsOf(player) ?? run.Mods;
        var at = player.Layout.Near((monster.X, monster.Y));
        async Task Drop(ItemCatalog.BaseType? type)
        {
            if (type is not { Supported: true }) return;
            var item = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(monster.Level, 1, 100) };
            var ground = new WorldItemObject(at.X, at.Y, item);
            uint id = player.Instance.Ground.Add(ground, player);
            await global::Game.SendGroundItem(player, id, ground, $"voidstone reward drops {type.Name}", justDropped: true);
        }

        if (ceremonial)
        {
            int chance = mods.Get(Stat.PctChanceToDropMavenChisels);
            if (chance <= 0) chance = MavenChiselBaseChancePct;
            chance = (int)Math.Clamp(chance * (100L + mods.Get(Stat.MapWitnessedMavenChiselDropChancePlusPct)) / 100, 0, 100);
            if (random.Next(100) < chance)
                await Drop(catalog.Row(random.Next(27, 32)));
        }
        if (!originator) return;
        int astrolabeChance = (int)Math.Clamp((long)AstrolabeBaseChancePermyriad
            + mods.Get(Stat.ChanceForFinalMapBossToDropAstrolabePermyriad)
            + mods.Get(Stat.MapChanceForFinalMapBossToDropAstrolabePermyriad), 0, 10000);
        if (!Shaped(run) && random.Next(10000) < astrolabeChance)
        {
            var choices = AstrolabesAndVaults.Astrolabes.Values.Select(a => catalog.ById(a.AstrolabeItemId))
                .OfType<ItemCatalog.BaseType>().Where(t => t.Supported).DistinctBy(t => t.Hash).ToArray();
            if (choices.Length > 0) await Drop(choices[random.Next(choices.Length)]);
        }
        if (random.Next(10000) < ExceptionalSupportChancePermyriad)
        {
            var choices = catalog.All.Where(t => t.Supported && t.DropLevel <= monster.Level && GemSources.IsExceptionalSupport(t)).ToArray();
            if (choices.Length > 0) await Drop(choices[random.Next(choices.Length)]);
        }
    }
}
