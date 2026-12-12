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

    internal static void Equipment(DropRoll roll)
    {
        var player = roll.Player;
        if (global::Game.MapRunOf(player) is not { Atlas: true, Area.Tier: > 0 } run
            || AtlasProgress.OfArea(run.Area.Id) is not { IsNormalMap: true, RequiresSpecificItem: false }
            || ValdoMaps.InValdoMap(player)
            || !(run.Mods.ContentFlags.Contains(MapInfluence.OriginatorVoidstoneRewards)
                || player.Character.LeagueQuestFlags.Contains(MemoryTears.LqfDreadDefeated))) return;
        int lucky = (global::Game.MapModsOf(player) ?? run.Mods).Get(Stat.MapZanaInfluenceEquipmentItemLuckyChancePct);
        roll.Changes.Add((drop, random) =>
        {
            var type = drop.Type;
            bool equipment = type.Components.Contains("Weapon") || type.Components.Contains("Armour")
                || type.Class is "Amulet" or "Ring" or "Belt" or "Quiver";
            return equipment && drop.Item.Rarity != ItemRarity.Unique && !drop.Item.Corrupted
                && drop.Item.MemoryStrands == 0 && random.Next(100) < MemoryStrandsChancePct
                ? [drop with { Item = drop.Item with { MemoryStrands = global::Game.RollMemoryStrands(random, lucky) } }]
                : [drop];
        });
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
        if (run.ContentData?.ContainsKey("atlas.shapedQuadrant") != true && random.Next(10000) < astrolabeChance)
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
