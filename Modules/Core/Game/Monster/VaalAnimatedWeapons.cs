using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static HashSet<(int Class, ushort Visual)> VaalAnimatedWeaponPool = [];

    static void LoadVaalAnimatedWeaponPool()
    {
        VaalAnimatedWeaponPool = [];
        if (!ClientTables.Has("ItemVisualIdentity")) return;
        var visuals = ClientTables.Table("ItemVisualIdentity");
        foreach (var row in ClientTables.TableOrEmpty("AnimateWeaponUniques"))
            if (row.IntOrNull("ItemVisualIdentity") is int visual && visual >= 0 && visual < visuals.Count
                && row.IntOrNull("ItemClass") is int itemClass && visuals[visual].Int("HASH16") is > 0 and <= ushort.MaxValue and var hash)
                VaalAnimatedWeaponPool.Add((itemClass, (ushort)hash));
    }

    static bool ConsumeAnimatedSourceLocked(Player player, AnimatedSource? source, Func<bool>? admit = null)
    {
        // An item held for another party member (party loot allocation) is not theirs to animate.
        if (source?.Ground is { } ground)
            return !player.Instance.Ground.AllocatedToOther(source.Id, player)
                && player.Instance.Ground.Take(source.Id, ground, admit) is not null;
        if (source?.BladeSource is not { } blades) return admit is null;
        if (!player.LingeringBladeSources.Contains(blades)) return false;
        double now = AreaTime(player);
        int blade = blades.Blades.FindIndex(b => b.Id == source.Id && b.Landed == 0 && b.Gone > now);
        if (blade < 0 || admit is not null && !admit()) return false;
        blades.Blades.RemoveAt(blade);
        return true;
    }

    static IEnumerable<Item> RollVaalWeapons(Player player, int minimum, int maximum)
    {
        var items = ItemsFor(player);
        var skills = SkillsFor(player);
        var uniques = UniquesFor(player);
        var definitions = uniques.All.Where(unique => items.Find(unique.BaseTypeId) is { } type
            && type.Class is not ("Bow" or "Wand") && skills.WeaponBase(type.Row) is not null).ToArray();
        AreaRng(player).Shuffle(definitions);
        foreach (var definition in definitions)
        {
            if (uniques.Create(definition, AreaRng(player)) is not { } item || items.ByHash(item.TypeHash) is not { } type
                || type.Class is "Bow" or "Wand" || skills.WeaponBase(type.Row) is null
                || !VaalAnimatedWeaponPool.Contains((type.ClassRow, item.VisualIdentity))) continue;
            int required = ItemModStats.LevelRequirement(item, type.DropLevel, items.Mods);
            if (required >= minimum && required <= maximum) yield return item;
        }
    }

    sealed record VaalWeaponSource(uint Id, (int X, int Y) At, WorldItemObject? Ground, BladefallTrarthusState? Blades);

    static IEnumerable<VaalWeaponSource> VaalWeaponSources(Player player, SupportedGem gem, (int X, int Y) aim, double radius)
    {
        var definition = SummonData.Find("VaalAnimateWeapon")!;
        foreach (var (id, ground) in player.Instance.Ground.Within(aim.X, aim.Y, radius,
            ground => AnimatedItemSlot(player, definition, gem, ground.Item) != 0))
        {
            var origin = player.Instance.Ground.Origin(id);
            if ((origin.Shared || ReferenceEquals(origin.By, player)) && !player.Instance.Ground.AllocatedToOther(id, player))
                yield return new(id, (ground.GridX, ground.GridY), ground, null);
        }
        double now = AreaTime(player);
        foreach (var state in player.LingeringBladeSources)
            foreach (var blade in state.Blades)
                if (blade.Landed == 0 && blade.Gone > now && Dist(aim, blade.At) <= radius)
                    yield return new(blade.Id, blade.At, null, state);
    }

    static async Task<bool> ReleaseVaalWeapons(Player player, ushort source, SupportedGem gem, (int X, int Y) aim, Func<bool> current)
    {
        // The client supplies no radius for its ground search. Use the ordinary animated-item pickup radius.
        const double searchRadius = 15;
        var definition = SummonData.Find("VaalAnimateWeapon")!;
        int cap = Math.Min(SummonLimit(player, definition, gem),
            GolemStat(gem.Stats, Stat.VaalAnimateWeaponRaiseUpToXWeaponsAsUniques));
        if (cap <= 0) return false;
        var candidates = VaalWeaponSources(player, gem, aim, searchRadius).OrderBy(entry => Dist(aim, entry.At)).ToArray();
        if (candidates.Length == 0) return true;
        double duration = SummonDuration(player, definition, gem);
        int minimum = GolemStat(gem.Stats, Stat.VaalAnimateWeaponMinimumLevelRequirement);
        int maximum = GolemStat(gem.Stats, Stat.AnimateItemMaximumLevelRequirement);
        using var weapons = RollVaalWeapons(player, minimum, maximum).GetEnumerator();
        int summoned = 0;
        Item? replacement = null;
        foreach (var entry in candidates)
        {
            if (!current()) return false;
            if (replacement is null)
            {
                if (!weapons.MoveNext()) break;
                replacement = weapons.Current;
            }
            var animated = new AnimatedSource(entry.Id, entry.Ground, new() { [2] = replacement }, BladeSource: entry.Blades);
            if (await SummonFighterCore(player, source, definition, entry.At,
                current: current, remaining: duration, triggered: true, preparedEquipment: animated) == 0) continue;
            replacement = null;
            if (++summoned >= cap) break;
        }
        return true;
    }
}
