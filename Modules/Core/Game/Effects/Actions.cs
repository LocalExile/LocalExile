using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Implementations for expanded effect actions:
    //   count, summon, drop, projectile, item, area, and expanded remove (buffs, charges, curses, ailments).

    // ---- 1. Stored actor counters (action: count) --------------------------------------------------------------------

    sealed class RuleCounterStore
    {
        public readonly Dictionary<string, (double Value, double Until)> Values = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly RuleTable<Player, RuleCounterStore> PlayerRuleCounters = new();
    static readonly RuleTable<SpawnedMonster, RuleCounterStore> MonsterRuleCounters = new();

    static double ReadCounter(RuleCounterStore store, string name, double now)
    {
        lock (store)
        {
            if (!store.Values.TryGetValue(name, out var entry)) return 0;
            if (now > 0 && now >= entry.Until) { store.Values.Remove(name); return 0; }
            return entry.Value;
        }
    }

    static double MutateCounter(RuleCounterStore store, string name, string change, double amount, double max, double seconds, double now)
    {
        lock (store)
        {
            double current = 0;
            if (store.Values.TryGetValue(name, out var existing) && !(now > 0 && now >= existing.Until))
                current = existing.Value;
            double next = change switch
            {
                "set" => amount,
                "reset" => 0,
                _ => current + amount,
            };
            if (max > 0) next = Math.Min(max, next);
            if (next < 0) next = 0;
            if (change == "reset" || next == 0)
            {
                store.Values.Remove(name);
                return 0;
            }
            double until = seconds > 0 ? now + seconds : double.PositiveInfinity;
            store.Values[name] = (next, until);
            return next;
        }
    }

    public static double RuleCounterValue(Player player, string name, double now = 0) =>
        PlayerRuleCounters.TryGetValue(player, out var store) ? ReadCounter(store, name, now) : 0;

    public static double RuleCounterValue(SpawnedMonster monster, string name, double now = 0) =>
        MonsterRuleCounters.TryGetValue(monster, out var store) ? ReadCounter(store, name, now) : 0;

    public static double ChangeRuleCounterLocked(Player player, string name, string change, double amount,
        double max = 0, double seconds = 0, double now = 0) =>
        MutateCounter(PlayerRuleCounters.GetOrCreateValue(player), name, change, amount, max, seconds, now > 0 ? now : ProjectileWorldTime(player));

    public static double ChangeRuleCounterLocked(SpawnedMonster monster, string name, string change, double amount,
        double max = 0, double seconds = 0, double now = 0) =>
        MutateCounter(MonsterRuleCounters.GetOrCreateValue(monster), name, change, amount, max, seconds, now);

    // ---- Shared monster spawn helper for summon & area actions -------------------------------------------------------

    static (int X, int Y) WalkableRuleCell(Player player, (int X, int Y) anchor)
    {
        bool Walkable(int x, int y) =>
            (player.Layout.Walkable is not { } floor || floor(x, y)) && !player.Barrier.Contains((x, y));
        if (Walkable(anchor.X, anchor.Y)) return anchor;
        var near = player.Layout.Near(anchor);
        if (Walkable(near.X, near.Y)) return near;
        for (int r = 1; r <= 6; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && Walkable(anchor.X + dx, anchor.Y + dy))
                        return (anchor.X + dx, anchor.Y + dy);
        return anchor;
    }

    static void QueueRuleMonsterSpawnLocked(Player player, uint id, MonsterCatalog.Variety? variety, byte level,
        (int X, int Y) at, uint life, string displayName, bool minion, string logPrefix)
    {
        if (variety is null) return;
        ushort row = (ushort)variety.Row;
        uint type = InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level));
        var stats = minion ? MinionStats : null;
        IReadOnlyList<(uint Key, byte Kind, uint Value)> baseData = minion
            ? [(MonsterObject.OwnerKey, 4, player.Id), (MonsterObject.SelfKey, 4, id)]
            : [];
        var obj = new MonsterObject(at.X, at.Y, life, variety.ComponentsOrBase, variety.AnimatedObject,
            MonsterRarity.Normal, displayName, variety.StateMachine, 1, Team: minion ? (ushort)0 : (ushort)1, Stats: stats)
        {
            ObjectFlags = 0x02,
            Chain = variety.Chain,
            LifeData = variety.LifeData,
            Mana = life > 0 ? (uint)(200 + level * 15) : 0u,
            StatsTrailingFloat = 3.0f,
            StatsTrailingFlag = 1,
            Equipped = variety.Weapons,
            BaseData = baseData,
            Blocking = variety.PositionedBlocking,
            IsMinion = minion,
        };
        byte[] create = InstanceEntities.CreateObject(id, type, obj.Blob());
        player.Minions.OutputQueue.Add(new([], $"{logPrefix} type", Kind: PlayerMinions.OutputKind.MonsterType, MonsterType: (row, level)));
        player.Minions.OutputQueue.Add(new(create, $"0x02bb {logPrefix} 0x{id:x} {variety.Id}", WorldId: id, CreatesObject: true));
    }

    // ---- 2. Summon minions (action: summon) --------------------------------------------------------------------------

    const int MaxRuleSummonsPerFire = 32;
    const int MaxRuleAreaActionsPerFire = 32;
    const int MaxRuleItemMods = 64;

    /// <summary>Summons <paramref name="count"/> friendly minion(s) of <paramref name="which"/> at the resolved
    /// <paramref name="points"/>, enforcing <paramref name="limit"/> (0 = unlimited) by retiring oldest matching minions.</summary>
    public static List<PlayerMinions.Minion> SummonByRuleLocked(Player player, string which, (int X, int Y)[] points,
        int count, int limit, double seconds, double now)
    {
        var created = new List<PlayerMinions.Minion>();
        if (string.IsNullOrWhiteSpace(which) || count <= 0 || points.Length == 0
            || player.Closed || player.LeavingArea || player.Area is null || InTown(player))
            return created;
        count = Math.Min(count, MaxRuleSummonsPerFire);
        int toSpawn = limit > 0 ? Math.Min(count, limit) : count;
        if (!double.IsFinite(seconds)) seconds = 0;

        var variety = Monsters.Find(which);
        string kind = variety?.Name ?? which;
        byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
        uint baseLife = variety is not null && Monsters.BaseLife(variety, level) is int vLife and > 0
            ? (uint)Math.Max(100, vLife)
            : (uint)Math.Max(100, player.Pools.Life / 2);

        bool statsDirty = false;
        if (limit > 0)
        {
            var existing = player.Minions.All
                .Where(m => m.RuleSummoned && !m.Monster.Dead && m.Monster.Life > 0 && m.Skill.Equals(which, StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m.Until)
                .ToList();
            int overflow = existing.Count + toSpawn - limit;
            List<byte>? linkBytes = null;
            bool linksEnded = false;
            for (int i = 0; i < overflow && i < existing.Count; i++)
            {
                var retire = existing[i];
                if (player.PlayerLife > 0 && player.Links.On(retire.Id) is { } link)
                {
                    EndLinkLocked(player, link, linkBytes ??= []);
                    linksEnded = true;
                }
                retire.Monster.Aggro = false;
                retire.Monster.Dead = true;
                retire.Monster.Life = 0;
                player.Minions.Remove(retire.Id);
                player.Area.Monsters.Remove(retire.Id);
                player.MinionOrigins.TryRemove(retire.Id, out _);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(retire.Id),
                    "rule summon limit retired", retire.Id, retire.Monster, PlayerMinions.OutputKind.Remove,
                    WorldId: retire.Id, RemovesObject: true));
                statsDirty = true;
            }
            if (linksEnded) LinksChangedLocked(player);
            if (linkBytes is { Count: > 0 })
                player.Minions.OutputQueue.Add(new([.. linkBytes], "links to retired rule minions end"));
        }

        for (int i = 0; i < toSpawn; i++)
        {
            var spot = WalkableRuleCell(player, points[i % points.Length]);
            uint id = player.TakeObjectId();
            var body = new SpawnedMonster(kind, new(spot.X, spot.Y, 1), 60, 8, baseLife)
            {
                ObjectId = id,
                Hostile = false,
                SummonerId = player.Id,
                Variety = variety,
                Level = level,
            };
            player.Area.Monsters[id] = body;
            var minion = new PlayerMinions.Minion(id, body, which, kind)
            {
                Until = seconds > 0 ? now + seconds : double.PositiveInfinity,
                Fights = true,
                RuleSummoned = true,
            };
            player.Minions.Add(minion);
            QueueRuleMonsterSpawnLocked(player, id, variety, level, spot, baseLife, kind, minion: true, "rule summon");
            statsDirty = true;
            created.Add(minion);
        }
        if (statsDirty)
        {
            player.Minions.StatRevision++;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.Golems);
        }
        return created;
    }

    // ---- 2. Drop items on the ground (action: drop) ------------------------------------------------------------------

    /// <summary>Creates and drops <paramref name="count"/> item(s) of base type <paramref name="what"/> on walkable
    /// ground at <paramref name="points"/>.</summary>
    public static List<uint> DropByRuleLocked(Player player, string what, (int X, int Y)[] points,
        int count, int stackSize, double now)
    {
        var ids = new List<uint>();
        if (string.IsNullOrWhiteSpace(what) || count <= 0 || points.Length == 0) return ids;
        var catalog = ItemsFor(player);
        var baseType = catalog.Find(what) ?? catalog.ById(what);
        if (baseType is null) return ids;
        var rng = AreaRng(player);
        byte itemLevel = baseType.MaxStack > 1 ? (byte)0 : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        ushort stack = (ushort)Math.Clamp(stackSize, 1, Math.Max(1, (int)baseType.MaxStack));
        for (int i = 0; i < count; i++)
        {
            var anchor = points[i % points.Length];
            var (x, y) = count > 1 ? ScatterDropPosition(player, anchor, rng) : anchor;
            if (!WalkableCell(player, x, y)) (x, y) = NearestWalkableDrop(player, x, y);
            var item = ItemCatalog.Create(baseType) with { StackSize = stack, ItemLevel = itemLevel };
            var ground = new WorldItemObject(x, y, item);
            if (player.Instance is { } instance)
            {
                uint id = instance.Ground.Add(ground, player);
                if (id == 0) continue;
                ids.Add(id);
                player.Minions.OutputQueue.Add(new([], null, id, null, PlayerMinions.OutputKind.GroundItem, At: (x, y)));
            }
        }
        return ids;

        static bool WalkableCell(Player p, int x, int y) =>
            (p.Layout.Walkable is not { } floor || floor(x, y)) && !p.Barrier.Contains((x, y));

        static (int X, int Y) NearestWalkableDrop(Player p, int x, int y)
        {
            for (int r = 1; r <= 6; r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && WalkableCell(p, x + dx, y + dy))
                            return (x + dx, y + dy);
            return (x, y);
        }
    }

    // ---- 4. Fire projectiles (action: projectile) --------------------------------------------------------------------

    public sealed record FiredRuleProjectile(uint Id, string Which, (int X, int Y) From, double AngleRad,
        double Speed, double Range, DamageType DamageType, double Damage, double FiredAt, int Hits);

    static readonly RuleTable<Player, List<FiredRuleProjectile>> RuleProjectiles = new();
    const int MaxRuleProjectilesPerPlayer = 64;

    /// <summary>Snapshot of rule projectiles currently tracked for <paramref name="player"/> (bounded to 64).</summary>
    public static IReadOnlyList<FiredRuleProjectile> RuleProjectilesOf(Player player)
    {
        if (!RuleProjectiles.TryGetValue(player, out var list)) return [];
        lock (list) return list.Count == 0 ? [] : [.. list];
    }

    internal static void ClearRuleProjectiles(Player player)
    {
        if (RuleProjectiles.TryGetValue(player, out var list))
            lock (list) list.Clear();
    }

    /// <summary>Fires <paramref name="count"/> projectile(s) in <paramref name="pattern"/> (<c>aim</c>, <c>fan</c>,
    /// or <c>nova</c>) from <paramref name="player"/> and resolves hits along each ray when <paramref name="damage"/> &gt; 0.</summary>
    public static List<FiredRuleProjectile> FireRuleProjectilesLocked(Player player, CombatEvent e, string which,
        string pattern, int count, double spreadDegrees, double speed, double range, string damageTypeName,
        double damage, double now)
    {
        var fired = new List<FiredRuleProjectile>();
        if (count <= 0 || player.Closed || player.LeavingArea || player.Area is null || InTown(player)) return fired;
        count = Math.Min(count, MaxRuleProjectilesPerPlayer);
        var from = player.Walk.Position(now);
        double baseAngle = 0;
        if (e.Monster is { } monster)
        {
            var to = monster.Walk.Position(now);
            baseAngle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        }
        else if (e is ChargeEvent.SkillUse { At: { } aim })
            baseAngle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);

        double spreadRad = (double.IsFinite(spreadDegrees) && spreadDegrees > 0 ? Math.Min(spreadDegrees, 360) : 45) * Math.PI / 180.0;
        double effectiveSpeed = double.IsFinite(speed) && speed > 0 ? speed : 80;
        double effectiveRange = double.IsFinite(range) && range > 0 ? Math.Min(range, 300) : 60;
        double effectiveDamage = double.IsFinite(damage) && damage > 0 ? damage : 0;
        var dmgType = Enum.TryParse<DamageType>(damageTypeName, true, out var parsed) ? parsed : DamageType.Physical;

        var store = RuleProjectiles.GetOrCreateValue(player);
        for (int i = 0; i < count; i++)
        {
            double angle = pattern switch
            {
                "nova" => baseAngle + i * (Math.Tau / count),
                "fan" => count == 1 ? baseAngle : baseAngle + (-0.5 + (double)i / (count - 1)) * spreadRad,
                _ => count == 1 ? baseAngle : baseAngle + (-0.5 + (double)i / (count - 1)) * (spreadRad * 0.25),
            };
            int hits = 0;
            if (effectiveDamage > 0)
            {
                double dx = Math.Cos(angle), dy = Math.Sin(angle);
                uint bestId = 0;
                SpawnedMonster? bestMonster = null;
                double bestProj = double.PositiveInfinity;
                foreach (var (mid, m) in player.Area.Monsters)
                {
                    if (m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable
                        || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)
                        || m.Effects[Stat.BaseCannotBeDamaged] > 0 || m.Effects[Stat.ImmuneToReflectedDamage] != 0)
                        continue;
                    var pos = m.Walk.Position(now);
                    double rx = pos.X - from.X, ry = pos.Y - from.Y;
                    double proj = rx * dx + ry * dy;
                    if (proj < 0 || proj > effectiveRange || proj >= bestProj) continue;
                    double perp = Math.Abs(rx * dy - ry * dx);
                    if (perp <= 4.0)
                    {
                        bestProj = proj;
                        bestId = mid;
                        bestMonster = m;
                    }
                }
                if (bestMonster is not null)
                {
                    DamageAttackerLocked(player, bestId, bestMonster, DamagePacket.Of(dmgType, effectiveDamage, effectiveDamage), now);
                    hits++;
                }
            }
            var record = new FiredRuleProjectile(player.TakeObjectId(), which, from, angle, effectiveSpeed, effectiveRange, dmgType, effectiveDamage, now, hits);
            fired.Add(record);
            lock (store)
            {
                if (store.Count >= MaxRuleProjectilesPerPlayer) store.RemoveAt(0);
                store.Add(record);
            }
        }
        return fired;
    }

    // ---- 5. Modify item (action: item) -------------------------------------------------------------------------------

    static readonly RuleTable<Item, StrongBox<Item>> ModifiedItems = new();

    /// <summary>The latest item produced by an <c>item</c> rule action on <paramref name="original"/> (or
    /// <paramref name="original"/> itself if unchanged).</summary>
    public static Item ModifiedItemOf(Item original)
    {
        if (!ModifiedItems.TryGetValue(original, out var box)) return original;
        lock (box) return box.Value!;
    }

    /// <summary>Applies an <c>item</c> rule action (<c>set_sockets</c>, <c>set_quality</c>, <c>add_quality</c>,
    /// <c>corrupt</c>, <c>set_rarity</c>, <c>add_mod</c>, <c>remove_mod</c>, <c>clear_mods</c>, <c>reroll_mods</c>,
    /// <c>use_up</c>) to the resolved <c>item_self</c> or <c>item_target</c>, persisting safely via
    /// <see cref="PlayerInventories"/> when inventory-owned.</summary>
    public static Item? ModifyItemByRuleLocked(Player player, EffectRules.Source? source, CombatEvent? e,
        string to, string what, string param, double value)
    {
        if (player.Closed || ResolveItem(source, e, to) is not { } target) return null;
        var current = target.Item;
        PlayerInventories? items = target.ItemId != 0 ? ItemsOf(player) : null;
        byte? invRow = items is not null ? items.RowOf(target.ItemId) : null;
        if (items is not null && (items.IsOffered(target.ItemId)
            || items.Items(PlayerInventories.Cursor).Any(i => i.Id == target.ItemId)
            || (invRow is byte lockedRow && PlayerInventories.IsMercenaryRow(lockedRow))))
            return current;
        if (items is not null && invRow is byte liveRow)
        {
            if (items.Items(liveRow).FirstOrDefault(i => i.Id == target.ItemId) is not { } live)
                return current;
            current = live.Item;
        }
        if (current.MercenaryLocked || current.Reservation is not null || current.Stolen) return current;
        if (current.Corrupted && what != "use_up") return current;
        var rng = AreaRng(player);
        var catalog = ItemsFor(player);
        var mods = catalog.Mods;
        Item updated = current;

        switch (what)
        {
            case "set_sockets":
            {
                int count = Math.Clamp(double.IsFinite(value) ? (int)Math.Round(value) : 0, 0, 6);
                if (catalog.ByHash(current.TypeHash) is { } baseType)
                    count = Math.Min(count, CurrencyEffects.LocalSocketCapacity(current, baseType, mods));
                if (count == current.Sockets.Count) break;
                if (current.Sockets.Skip(count).Any(s => s.Gem is not null)) break;
                if (count == 0) updated = current with { Sockets = [], Links = null };
                else
                {
                    var list = new ItemSocket[count];
                    for (int i = 0; i < count; i++)
                        list[i] = i < current.Sockets.Count ? current.Sockets[i] : new(SocketColour.White, null);
                    IReadOnlyList<byte>? links = null;
                    if (current.Links is { Count: > 0 } existingLinks)
                    {
                        var nextLinks = new List<byte>();
                        int left = Math.Min(count, current.Sockets.Count);
                        foreach (byte group in existingLinks)
                        {
                            if (left == 0) break;
                            byte take = (byte)Math.Min(group, left);
                            nextLinks.Add(take);
                            left -= take;
                        }
                        int covered = 0;
                        foreach (byte g in nextLinks) covered += g;
                        while (covered++ < count) nextLinks.Add(1);
                        links = nextLinks;
                    }
                    updated = current with { Sockets = list, Links = links };
                }
                break;
            }
            case "set_quality":
            {
                byte nextQuality = (byte)Math.Clamp(double.IsFinite(value) ? (int)Math.Round(value) : 0, 0, 100);
                if (nextQuality != current.Quality) updated = current with { Quality = nextQuality };
                break;
            }
            case "add_quality":
            {
                int delta = double.IsFinite(value) ? (int)Math.Round(value) : 0;
                int cap = Math.Max(20, (int)current.Quality);
                byte nextQuality = (byte)Math.Clamp(current.Quality + delta, 0, cap);
                if (nextQuality != current.Quality) updated = current with { Quality = nextQuality };
                break;
            }
            case "corrupt":
                if (!current.Corrupted) updated = current with { Corrupted = true };
                break;
            case "set_rarity":
                if (Enum.TryParse<ItemRarity>(param, true, out var rarity) && rarity != current.Rarity)
                    updated = current with { Rarity = rarity };
                break;
            case "add_mod":
                if (current.Mods.Count < MaxRuleItemMods && mods.ById(param) is { } modDef)
                {
                    var rolled = new int[modDef.Stats.Count];
                    for (int i = 0; i < modDef.Stats.Count; i++)
                    {
                        var (min, max) = modDef.RangeAt(i);
                        int lo = Math.Min(min, max), hi = Math.Max(min, max);
                        rolled[i] = lo == hi ? lo : (int)rng.NextInt64(lo, (long)hi + 1);
                    }
                    updated = current with { Mods = [.. current.Mods, new ItemMod(ModSection.Explicit, modDef.Hash, rolled)] };
                }
                break;
            case "remove_mod":
            {
                if (!string.IsNullOrEmpty(param))
                {
                    if (mods.ById(param) is { } named)
                    {
                        var list = current.Mods.ToList();
                        if (list.RemoveAll(m => m.Hash == named.Hash) > 0)
                            updated = current with { Mods = list };
                    }
                }
                else
                {
                    var list = current.Mods.ToList();
                    var explicitIdx = list.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit).Select(p => p.i).ToList();
                    if (explicitIdx.Count > 0)
                    {
                        list.RemoveAt(explicitIdx[rng.Next(explicitIdx.Count)]);
                        updated = current with { Mods = list };
                    }
                }
                break;
            }
            case "clear_mods":
                if (current.Mods.Any(m => m.Section == ModSection.Explicit))
                    updated = current with { Mods = [.. current.Mods.Where(m => m.Section != ModSection.Explicit)] };
                break;
            case "reroll_mods":
            {
                var list = new List<ItemMod>(current.Mods.Count);
                bool anyChanged = false;
                foreach (var m in current.Mods)
                {
                    if (m.Section != ModSection.Explicit || mods.ByHash(m.Hash) is not { } def) { list.Add(m); continue; }
                    var vals = new int[m.Values.Count];
                    bool modChanged = false;
                    for (int i = 0; i < vals.Length; i++)
                    {
                        if (i >= def.Stats.Count || ModScaling.Unscalable(def, i)) { vals[i] = m.Values[i]; continue; }
                        var (min, max) = def.RangeAt(i);
                        int lo = Math.Min(min, max), hi = Math.Max(min, max);
                        vals[i] = lo == hi ? lo : (int)rng.NextInt64(lo, (long)hi + 1);
                        if (vals[i] != m.Values[i]) modChanged = true;
                    }
                    list.Add(modChanged ? m with { Values = vals } : m);
                    anyChanged |= modChanged;
                }
                if (anyChanged) updated = current with { Mods = list };
                break;
            }
            case "use_up":
            {
                int spend = Math.Max(1, double.IsFinite(value) && value > 0 ? (int)Math.Round(value) : 1);
                ushort nextStack = (ushort)Math.Max(0, current.StackSize - spend);
                if (nextStack == 0 && current.Sockets.Any(s => s.Gem is not null)) break;
                if (nextStack != current.StackSize) updated = current with { StackSize = nextStack };
                break;
            }
        }
        if (ReferenceEquals(updated, current)) return current;
        if (items is not null && invRow is byte row)
        {
            if (what == "use_up" && updated.StackSize == 0)
            {
                if (items.Remove(row, target.ItemId) is null) return current;
            }
            else if (items.Change(row, target.ItemId, _ => updated) is null)
                return current;
            if (ItemModStats.EquipmentRows.Contains(row) || row == PlayerInventories.Flask)
                MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        MigrateItemRuleGrants(current, updated);
        Item original = source?.Thing is Item srcItem && to == "item_self" ? srcItem
            : e?.TargetItem is { } evItem && to == "item_target" ? evItem
            : current;
        var box = ModifiedItems.GetOrCreateValue(original);
        lock (box) box.Value = updated;
        if (!ReferenceEquals(current, original))
        {
            var curBox = ModifiedItems.GetOrCreateValue(current);
            lock (curBox) curBox.Value = updated;
        }
        return updated;
    }

    // ---- 6. Modify area (action: area) -------------------------------------------------------------------------------

    /// <summary>Modifies the target area: <c>add_stat</c>/<c>change_drops</c>, <c>add_patches</c>, or <c>add_packs</c>.</summary>
    public static void ModifyAreaByRuleLocked(Player player, string what, string param, double value, double radius,
        double seconds, double now, Func<bool>? standingOn = null)
    {
        if (player.Closed || player.LeavingArea || player.Area is null) return;
        switch (what)
        {
            case "add_stat" or "change_drops":
            {
                uint? statKey = param switch
                {
                    "quantity" => Stat.MapItemDropQuantityPlusPct,
                    "rarity" => Stat.MapItemDropRarityPlusPct,
                    "pack_size" => Stat.MapPackSizePlusPct,
                    _ => Program.Stats.Key(param),
                };
                if (statKey is not uint key || !double.IsFinite(value)) return;
                int amount = (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue);
                if (amount == 0) return;
                var set = GrantSets.GetOrCreateValue(player);
                var stats = new Dictionary<uint, int> { [key] = amount };
                if (standingOn is not null)
                {
                    string grantKey;
                    lock (set) grantKey = $"fx:{player.Id}:{++set.Serial}:area:{key}";
                    SetAreaRuleGrant(player.Area, grantKey, stats, () => standingOn() && !player.Closed && !player.LeavingArea);
                }
                else
                {
                    bool timed = double.IsFinite(seconds) && seconds > 0;
                    string grantKey;
                    if (timed) grantKey = $"fx:{player.Id}:area_timed:{key}";
                    else lock (set) grantKey = $"fx:{player.Id}:{++set.Serial}:area:{key}";
                    double until = timed ? now + seconds : double.PositiveInfinity;
                    SetAreaRuleGrant(player.Area, grantKey, stats, null, until);
                    if (timed)
                    {
                        lock (set) set.TimedArea[grantKey] = until;
                        StartGrantSteps(player, set);
                    }
                }
                break;
            }
            case "add_patches":
            {
                if (InTown(player)) return;
                int count = Math.Clamp(double.IsFinite(value) && value > 0 ? (int)Math.Round(value) : 1, 1, MaxRuleAreaActionsPerFire);
                double spread = double.IsFinite(radius) && radius > 0 ? Math.Min(radius, 200) : 40;
                double dur = double.IsFinite(seconds) && seconds > 0 ? seconds : 8;
                var points = GroundPointsLocked(player, DummyAreaEvent, "random", "self", count, spread, now);
                string kind = string.IsNullOrEmpty(param) ? "consecrated_ground" : param;
                foreach (var pt in points) PlaceRuleGroundLocked(player, kind, WalkableRuleCell(player, pt), 12, dur, now);
                break;
            }
            case "add_packs":
            {
                if (InTown(player)) return;
                int count = Math.Clamp(double.IsFinite(value) && value > 0 ? (int)Math.Round(value) : 1, 1, MaxRuleAreaActionsPerFire);
                double spread = double.IsFinite(radius) && radius > 0 ? Math.Min(radius, 200) : 40;
                var points = GroundPointsLocked(player, DummyAreaEvent, "random", "self", count, spread, now);
                if (points.Length == 0) return;
                var variety = string.IsNullOrEmpty(param) ? null : Monsters.Find(param);
                byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
                uint life = variety is not null && Monsters.BaseLife(variety, level) is int aLife and > 0 ? (uint)Math.Max(100, aLife) : 500u;
                string name = variety?.Name ?? (string.IsNullOrEmpty(param) ? "Pack Monster" : param);
                for (int i = 0; i < count; i++)
                {
                    var pt = WalkableRuleCell(player, points[i % points.Length]);
                    uint id = player.TakeObjectId();
                    player.Area.Monsters[id] = new SpawnedMonster(name, new(pt.X, pt.Y, 1), 60, 8, life)
                    {
                        ObjectId = id,
                        Hostile = true,
                        Variety = variety,
                        Level = level,
                    };
                    QueueRuleMonsterSpawnLocked(player, id, variety, level, pt, life, name, minion: false, "rule pack");
                }
                break;
            }
        }
    }

    internal static IDisposable CleanupRuleActionsOnUnload() => new RuleActionsCleanup();

    sealed class RuleActionsCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, list) in RuleProjectiles.ToArray())
                lock (list) list.Clear();
            RuleProjectiles.Clear();
            ModifiedItems.Clear();
            ResetRuleTargetGrantsOnUnload();
        }
    }

    // ---- 7. Expanded remove (ailments, curses, charges, buffs) -------------------------------------------------------

    public static void RemoveExtendedByRuleLocked(Player player, CombatEvent e, string what, string buffName,
        string to, string of, double seconds, double radius, double count, string? flags, string? kinds, double now)
    {
        bool excludeSelf = TargetFlag(flags, "exclude_self");
        bool playersOnly = TargetFlag(flags, "players_only");

        switch (what)
        {
            case "curses" or "hexes":
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                        ClearMonsterCursesLocked(player, enemy.Monster, includeMarks: what == "curses");
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                    {
                        if (what == "curses")
                        {
                            RemovePlayerCurses(recipient);
                            Automation(recipient).StatRevision++;
                        }
                        else if (DebuffsOf.TryGetValue(recipient, out var dset))
                        {
                            GameArea? area;
                            List<PlayerDebuff>? hexes = null;
                            lock (dset.BuffCommitGate)
                            {
                                lock (dset)
                                {
                                    area = dset.GameArea;
                                    if (area is not null && ReferenceEquals(area, recipient.Area))
                                    {
                                        for (int i = dset.Active.Count - 1; i >= 0; i--)
                                        {
                                            var c = dset.Active[i];
                                            if (c.Holder is not null || !IsPlayerCurseRow(c.Row)) continue;
                                            (hexes ??= []).Add(c);
                                            dset.Active.RemoveAt(i);
                                            dset.ActiveCurses.Remove(c.Row);
                                        }
                                    }
                                }
                                if (hexes is not null && area is not null)
                                    for (int i = 0; i < hexes.Count; i++)
                                    {
                                        var c = hexes[i];
                                        if (c.Row != 0)
                                            area.Buffs.Clear(recipient.Id, c.Row, c.Caster, tag: c.Instance);
                                    }
                            }
                            if (hexes is not null)
                            {
                                MarkPlayerStats(recipient, PlayerStatStep.Sources);
                                Automation(recipient).StatRevision++;
                            }
                        }
                    }
                }
                break;
            case "charges" or "endurance_charges" or "frenzy_charges" or "power_charges":
                ChargeType[] types = what switch
                {
                    "endurance_charges" => [ChargeType.Endurance],
                    "frenzy_charges" => [ChargeType.Frenzy],
                    "power_charges" => [ChargeType.Power],
                    _ => Charges.Types,
                };
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                        foreach (var type in types)
                            LoseMonsterChargeLocked(player.Area, enemy.Id, enemy.Monster, type, now, count: 0);
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                        foreach (var type in types)
                            ChargesOf(recipient).Enqueue(new ChargeEvent.RuleGain(new(type, ChargeGains.Gain.All, "remove rule")));
                    if (to == "minions" || (to == "allies_near" && !playersOnly))
                        foreach (var (owner, minion) in ResolveMinionsLocked(player, to, ParseTargetKinds(kinds), radius, playersOnly, now))
                            foreach (var type in types)
                                GrantMinionChargeByRuleLocked(owner, minion, type, "lose_all", 0, now);
                }
                break;
            case "buff" or "onslaught" or "phasing" or "arcane_surge" or "fortify":
            {
                string id = what == "buff" ? buffName : what;
                foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                {
                    double rNow = AreaTime(recipient);
                    switch (id.ToLowerInvariant())
                    {
                        case "onslaught":
                            KillOnslaughtOf(recipient).Until = rNow - 1;
                            MarkPlayerStats(recipient, PlayerStatStep.Onslaught);
                            if (ItemsFor(recipient).Onslaught is { } onslaught && !recipient.UtilityFlaskEffects.ShowsOnslaught
                                && !recipient.MagebloodBuffs.Values.Any(b => b.Extra is not null))
                                recipient.Area.Buffs.Clear(recipient.Id, onslaught.BuffRow, recipient.Id);
                            PresentStats(recipient);
                            break;
                        case "phasing":
                            recipient.PhasingUntil = 0;
                            SkillDynamic.MarkChanged(recipient, SkillDynamicKey.Phasing);
                            if (!recipient.IsPhasing) recipient.Area.Buffs.Clear(recipient.Id, PhasingBuffRow, recipient.Id);
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        case "arcane_surge":
                            recipient.SupportGems.ClearArcaneSurge();
                            if (recipient.SupportGems.PresentedArcaneSurge != 0 && !ManaFlaskArcaneSurge(recipient))
                            {
                                recipient.Area.Buffs.Clear(recipient.Id, ArcaneSurgeBuffRow, recipient.Id);
                                recipient.SupportGems.PresentedArcaneSurge = 0;
                            }
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        case "fortify":
                            FortificationOf(recipient).Clear();
                            recipient.Area.Buffs.Clear(recipient.Id, FortificationBuffRow, recipient.Id);
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        default:
                            if (!string.IsNullOrEmpty(id)) RemoveTimedBuffLocked(recipient, id);
                            break;
                    }
                }
                break;
            }
            default:
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    bool all = what == "ailments", elemental = all || what == "elemental";
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                    {
                        var m = enemy.Monster;
                        bool changed = false;
                        if (all || what == "bleeding")
                        {
                            SettleBleeding(m, now);
                            m.Bleeds.RemoveActive(now);
                            m.ClearSourceMarks(InflictedKeys[(int)AilmentType.Bleed]);
                            changed = true;
                        }
                        if (all || what == "poison")
                        {
                            m.Poisons.EndAt(now);
                            m.ClearSourceMarks(InflictedKeys[(int)AilmentType.Poison]);
                            changed = true;
                        }
                        if (elemental || what == "ignite")
                        {
                            AccrueIgniteLocked(m, now);
                            m.Ignites.RemoveActive(now);
                            m.EndSourceMarks(InflictedKeys[(int)AilmentType.Ignite], now);
                            m.EndSourceMarks(OwnInflictedKeys[(int)AilmentType.Ignite], now);
                            EndSpreadMarks(m, AilmentType.Ignite, now);
                            EndCopiedResistance(m, AilmentType.Ignite, now);
                            if (WitherExpiryFloors.TryGetValue(m, out _))
                            {
                                RecordTimedWitherUntil(m, now);
                                WitherExpiryFloors.Remove(m);
                            }
                            changed = true;
                        }
                        if (elemental || what == "chill_freeze")
                        {
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Chill, now);
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Freeze, now);
                        }
                        if (elemental || what == "shock")
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Shock, now);
                        if (changed) m.PresentationChanged?.Invoke();
                    }
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                        RemoveByRuleLocked(recipient, what, seconds, ReferenceEquals(recipient, player) ? now : AreaTime(recipient));
                }
                break;
        }
    }
}
