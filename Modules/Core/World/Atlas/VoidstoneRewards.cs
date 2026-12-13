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
    const string Communion = "Metadata/Items/Gems/SupportGemMinionPact";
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

    // Only these encounter bosses. No map completion credit, final-map chance bonuses, Memory
    // rewards or Maven chisels. An in-map Trialmaster leaves the map's own boss roll intact.
    static void Encounter(DropRoll roll, Random random)
    {
        var p = roll.Player;
        if (global::Game.MapRunOf(p) is not { } run) return;
        bool catarina = roll.Monster.VarietyId == "Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2";
        bool originator;
        if ((catarina && run.Area.Id == Mastermind)
            || (Temple(run.Area.Id) && roll.Monster.VarietyId == "Metadata/Monsters/LeagueIncursion/VaalSaucerBoss"))
            originator = (run.ContentData?.GetValueOrDefault(OriginatorKey)
                ?? p.Instance.ContentState.GetValueOrDefault(OriginatorKey)) == "1";
        else if (roll.Monster.VarietyId == "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBoss"
            && run is { Atlas: true, Area.Tier: > 0 } && !ValdoMaps.InValdoMap(p)
            && run.Area.Id != "MapWorldsUltimatumBossArena")
            originator = run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards);
        else return;

        // The Catarina pool already rolls Communion independently. Never roll a second support.
        if (catarina && (!originator || !LeagueFor(p).Rules.AllowsGemBase(Communion)
            || !LeagueFor(p).Rules.AllowsGemEffect("SupportMinionPact")
            || ItemsFor(p).ById(Communion) is not { Supported: true } gem || roll.Monster.Level < gem.DropLevel))
            roll.AddTransform(drops =>
            {
                int at = drops.FindIndex(d => d.Type.Id == Communion);
                if (at >= 0) drops.RemoveAt(at);
            });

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
        double chancePct = OriginatorStrandDrops.ChancePct(MemoryStrandsChancePct, mods);
        int lucky = mods.Get(Stat.MapZanaInfluenceEquipmentItemLuckyChancePct);
        roll.Changes.Add((drop, random) =>
            drop.Item.MemoryStrands == 0 && OriginatorStrandDrops.Eligible(drop) && random.NextDouble() * 100 < chancePct
                ? [drop with { Item = drop.Item with { MemoryStrands = global::Game.RollMemoryStrands(random, lucky) } }]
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
