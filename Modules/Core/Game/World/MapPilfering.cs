using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>
/// Divination Scarab of Pilfering: divination cards dropped in a map are taken by its default map bosses instead of
/// lying on the ground. Each card grants every default map boss 5% increased Toughness and 1% increased damage and heals
/// them to full. The final default map boss returns the stolen cards when killed, duplicated by the scarab.
/// </summary>
public static class MapPilfering
{
    public const string AppliedSource = "DivinationPilfering";
    const string SaveKey = "MapPilfering/cards";

    sealed class State
    {
        public List<CharacterSaves.SavedItem> Cards { get; set; } = [];
        public long Stolen { get; set; }
        public bool PendingForms { get; set; }
    }

    static readonly Store<InstanceState, State> States = new();

    static State StateOf(InstanceState instance) => States.GetValue(instance, _ => Load(instance));

    static State Load(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(SaveKey, out string? saved)) return new();
        try { return JsonSerializer.Deserialize<State>(saved) ?? new(); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            Console.WriteLine($"[map-pilfering] could not read stolen cards: {ex.Message}");
            return new();
        }
    }

    static void Save(InstanceState instance, State state)
    {
        string saved;
        lock (state) saved = JsonSerializer.Serialize(state);
        instance.ContentState[SaveKey] = saved;
    }

    static bool Active(Player player) =>
        MapRunOf(player) is not null
        && (MapModsOf(player)?.Get(Stat.MapDivinationCardsSentToBoss) ?? 0) > 0;

    static bool ContainsRow(IReadOnlyList<int> rows, int row)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] == row) return true;
        return false;
    }

    static bool IsDefaultMapBoss(Player player, MonsterCatalog.Variety? variety) =>
        variety is not null && MapRunOf(player) is not null
        && Packs.For(player.Layout.Id)?.Bosses is { Count: > 0 } bosses && ContainsRow(bosses, variety.Row);

    static bool IsLivingDefaultBoss(SpawnedMonster monster, IReadOnlyList<int> bosses, SpawnedMonster? except)
    {
        if (except is not null && (ReferenceEquals(monster, except) || except.ObjectId != 0 && monster.ObjectId == except.ObjectId))
            return false;
        return monster.Hostile && !monster.Dead && monster.Life > 0
            && monster.Variety is { } variety && ContainsRow(bosses, variety.Row);
    }

    static bool AnyDefaultBossAlive(Player player, IReadOnlyList<int> bosses, SpawnedMonster? except)
    {
        foreach (var monster in player.Area.Monsters.Values)
            if (IsLivingDefaultBoss(monster, bosses, except)) return true;
        foreach (var monster in player.Area.DormantMonsters.Values)
            if (IsLivingDefaultBoss(monster, bosses, except)) return true;
        foreach (var saved in player.Instance.World.HeldBackMonsters)
            if (saved.Hostile && saved.Life > 0 && ContainsRow(bosses, saved.Variety)) return true;
        return false;
    }

    static bool AnyDefaultBossRemaining(Player player)
    {
        if (MapRunOf(player) is null || CurrentMapBossesKilled(player)) return false;
        if (Packs.For(player.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return false;
        if (AnyDefaultBossAlive(player, bosses, except: null)) return true;
        var state = StateOf(player.Instance);
        lock (state) return state.PendingForms;
    }

    static bool AnyLivingVariety(Player player, string varietyId) =>
        player.Area.Monsters.Values.Any(m => m.Variety?.Id == varietyId && !m.Dead && m.Life > 0)
        || player.Area.DormantMonsters.Values.Any(m => m.Variety?.Id == varietyId && !m.Dead && m.Life > 0);

    // A later form or phase the fight brings after this death; the kill waits for it before returning the cards.
    static bool HasPendingFollowUp(Player player, MonsterCatalog.Variety variety)
    {
        string area = player.Layout.Id;
        if (MalachaiEncounter.IsCoreMapArea(area) && variety.Id == MalachaiEncounter.MalachaiMapP1) return true;
        if (area == BossForms.MaelstromArea && variety.Id == BossForms.MaelstromFirst) return true;
        foreach (var rule in QuestsOf(player).FormsAfter(area, variety.Id))
            if (Monsters.Find(rule.Next) is { Supported: true } boss && boss.Id == rule.Next) return true;
        string? next = QuestsOf(player).SecondForm(area, variety.Id);
        if (next is not null && Monsters.Find(next) is { Supported: true } form && form.Id == next) return true;
        return MapBossFights.Current.FormsAfter(area, variety.Id, id => AnyLivingVariety(player, id)) is not null;
    }

    static int Scale(long cards, int perCard)
    {
        if (cards <= 0 || perCard <= 0) return 0;
        return cards > int.MaxValue / perCard ? int.MaxValue : (int)(cards * perCard);
    }

    public static IReadOnlyDictionary<uint, int>? SpawnEffects(Player player, MonsterCatalog.Variety variety)
    {
        if (!Active(player) || !IsDefaultMapBoss(player, variety)) return null;
        long stolen;
        var state = StateOf(player.Instance);
        lock (state) stolen = state.Stolen;
        if (stolen <= 0) return null;
        var mods = MapModsOf(player)!;
        int toughness = Scale(stolen, mods.Get(Stat.MapBossTankinessPlusPctPerDivinationCard));
        int damage = Scale(stolen, mods.Get(Stat.MapBossDamagePlusPctPerDivinationCard));
        var effects = new Dictionary<uint, int>();
        if (toughness > 0) effects[MonsterToughness] = toughness;
        if (damage > 0) effects[Stat.DamagePlusPct] = damage;
        return effects.Count == 0 ? null : effects;
    }

    public static bool Claim(Player player, WorldItemObject ground)
    {
        if (ground.PlayerDropped) return false;
        if (!Active(player)) return false;
        var item = ground.Item;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { Class: "DivinationCard" }) return false;
        if (!AnyDefaultBossRemaining(player)) return false;
        int stack = Math.Max(1, (int)item.StackSize);
        var state = StateOf(player.Instance);
        string saved;
        long stolen;
        lock (state)
        {
            state.Cards.Add(CharacterSaves.ToSaved(item, catalog.Mods));
            state.Stolen += stack;
            stolen = state.Stolen;
            saved = JsonSerializer.Serialize(state);
        }
        player.Instance.ContentState[SaveKey] = saved;
        var mods = MapModsOf(player)!;
        int addToughness = Scale(stack, mods.Get(Stat.MapBossTankinessPlusPctPerDivinationCard));
        int addDamage = Scale(stack, mods.Get(Stat.MapBossDamagePlusPctPerDivinationCard));
        ApplyLiveBonuses(player, addToughness, addDamage);
        Console.WriteLine($"[map-pilfering] {CharacterName(player)}: pilfered {catalog.ByHash(item.TypeHash)?.Name} x{stack} ({stolen} stolen)");
        return true;
    }

    public static void ReleaseOnKill(Player player, SpawnedMonster monster, List<ItemDrops.Drop> drops)
    {
        if (!Active(player) || monster.Rarity != MonsterRarity.Unique || !IsDefaultMapBoss(player, monster.Variety))
            return;
        if (Packs.For(player.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return;
        var instance = player.Instance;
        var state = StateOf(instance);
        if (AnyDefaultBossAlive(player, bosses, monster)) return;
        if (HasPendingFollowUp(player, monster.Variety!))
        {
            bool changed;
            lock (state)
            {
                changed = !state.PendingForms;
                state.PendingForms = true;
            }
            if (changed) Save(instance, state);
            return;
        }
        List<CharacterSaves.SavedItem> saved;
        lock (state)
        {
            saved = [.. state.Cards];
            state.Cards.Clear();
            state.Stolen = 0;
            state.PendingForms = false;
        }
        instance.ContentState.TryRemove(SaveKey, out _);
        if (saved.Count == 0) return;
        var catalog = ItemsFor(player);
        bool duplicate = (MapModsOf(player)?.Get(Stat.MapBossDivinationCardsDuplicated) ?? 0) > 0;
        int copies = duplicate ? 2 : 1;
        int released = 0;
        foreach (var savedCard in saved)
        {
            Item item;
            try { item = CharacterSaves.FromSaved(savedCard, catalog); }
            catch (Exception ex)
            {
                Console.WriteLine($"[map-pilfering] could not restore a stolen card: {ex.Message}");
                continue;
            }
            if (catalog.ByHash(item.TypeHash) is not { } type) continue;
            for (int i = 0; i < copies; i++)
            {
                drops.Add(new ItemDrops.Drop(i == 0 ? item : item with { }, type));
                released++;
            }
        }
        Console.WriteLine($"[map-pilfering] {CharacterName(player)}: final map boss {monster.Label} returned " +
            $"{saved.Count} stolen card stack(s), {released} card item(s) (x{copies})");
    }

    static void ApplyLiveBonuses(Player player, int addToughness, int addDamage)
    {
        var delta = new Dictionary<uint, int>();
        if (addToughness > 0) delta[MonsterToughness] = addToughness;
        if (addDamage > 0) delta[Stat.DamagePlusPct] = addDamage;
        var world = player.Area;
        foreach (var (id, monster) in world.Monsters)
            if (monster.Hostile && !monster.Dead && monster.Life > 0 && IsDefaultMapBoss(player, monster.Variety))
                Apply(player, world, id, monster, delta, addDamage);
        foreach (var (id, monster) in world.DormantMonsters)
            if (monster.Hostile && !monster.Dead && monster.Life > 0 && IsDefaultMapBoss(player, monster.Variety))
                Apply(player, world, id, monster, delta, addDamage);
    }

    static void Apply(Player player, GameArea world, uint id, SpawnedMonster monster,
        IReadOnlyDictionary<uint, int> delta, int addDamage)
    {
        int oldDamagePct = monster.Mods.Effects[Stat.DamagePlusPct];
        if (delta.Count > 0)
        {
            monster.Mods = monster.Mods with { Effects = monster.Mods.Effects.Combine(delta) };
            if (!monster.Mods.AppliedSources.Contains(AppliedSource, StringComparer.Ordinal))
                monster.Mods = monster.Mods with { AppliedSources = [.. monster.Mods.AppliedSources, AppliedSource] };
            if (!RefreshTormentKit(player, monster) && addDamage > 0)
            {
                double oldFactor = Math.Max(0.0, 1 + oldDamagePct / 100.0);
                double newFactor = Math.Max(0.0, 1 + (oldDamagePct + addDamage) / 100.0);
                if (oldFactor > 0 && newFactor != oldFactor) ScaleAttacks(monster, newFactor / oldFactor);
            }
        }
        monster.Life = monster.MaxLife;
        bool shown = world.Monsters.TryGetValue(id, out var active) && ReferenceEquals(active, monster);
        if (shown)
        {
            world.Life.Set(id, AreaLife.LifePool, monster.Life);
            if (monster.Attack is { } attack) SetStats(player, id, attack.Stats());
        }
        SyncOrigin(player, id, monster, shown);
    }

    static void ScaleAttacks(SpawnedMonster monster, double ratio)
    {
        if (monster.Attack is { } attack)
            monster.Attack = attack with { Damage = attack.Damage.Scale(ratio).Round() };
        if (monster.Kit is MonsterKitSkill[] kit)
            for (int i = 0; i < kit.Length; i++)
                kit[i] = kit[i] with { Attack = kit[i].Attack with { Damage = kit[i].Attack.Damage.Scale(ratio).Round() } };
    }

    static void SyncOrigin(Player player, uint id, SpawnedMonster monster, bool shown)
    {
        var origins = player.Instance.World.MonsterOrigins;
        if (!origins.TryGetValue(id, out var origin)) return;
        var skills = TormentSkills(player, monster, origin.Object.Skills);
        var client = new List<(uint Key, int Value)>();
        if (monster.Attack is { } attack) client.AddRange(attack.Stats());
        var keys = client.Count == 0 ? null : client.Select(c => c.Key).ToHashSet();
        var obj = origin.Object with { Mods = monster.Mods.Mods, Life = monster.Life, Skills = skills };
        if (keys is not null)
            obj = obj with { Stats = [.. (origin.Object.Stats ?? []).Where(s => !keys.Contains(s.Key)), .. client] };
        origins[id] = origin with { Object = obj };
        if (!shown || !player.Area.Owned) return;
        var magic = new BlobWriter();
        MagicProperties.Write(magic, (byte)monster.Rarity, identified: true, monster.Mods.Mods, monster.Mods.NameWords, origin.Object.Name);
        magic.U8(0);
        player.Area.Delta.Add(id, InstanceEntities.ComponentUpdate(id, 2, magic.ToArray()),
            $"map pilfering boss 0x{id:x} mods");
        if (skills is { Count: > 0 })
            foreach (var batch in InstanceEntities.PlayerSkillsChangeBatches(id, skills, []))
                player.Area.Delta.Add(id, batch, $"map pilfering boss 0x{id:x} skills");
    }
}
