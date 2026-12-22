using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MapEssences
{
    /// <summary>Crystal Resonance's map-boss half (atlas_essence_3_5, map_essence_X_mods_inherited_by_map_boss): every
    /// imprisoned monster slain grants the map boss a random essence modifier from that monster's essences; the boss is
    /// not imprisoned, its life is recovered when it gains a modifier, and it drops the inherited essences when slain.
    /// The essences are kept here for the drop; the boss's own mods/life carry the modifiers (and persist through the
    /// instance's MonsterOrigins record). The pending list is saved in ContentState so a module reload between kills
    /// does not drop it.</summary>
    sealed class BossInheritance
    {
        public List<int> Essences { get; init; } = [];
        public int Applied { get; set; }
    }
    sealed record SavedBossInheritance(int[] Essences, int Applied);
    const string CrystalSaveKey = "Essence/crystal-resonance";
    static readonly RuleTable<InstanceState, BossInheritance> Inherited = new();
    const string CrystalCarrier = "Essence.CrystalResonance.Carrier";

    static BossInheritance? LoadInherited(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(CrystalSaveKey, out var text)) return null;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedBossInheritance>(text);
            if (saved is null || saved.Essences.Length == 0) return null;
            return new BossInheritance
            {
                Essences = [.. saved.Essences],
                Applied = Math.Clamp(saved.Applied, 0, saved.Essences.Length),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static BossInheritance? GetInherited(InstanceState instance)
    {
        if (Inherited.TryGetValue(instance, out var cached)) return cached;
        return LoadInherited(instance) is { } loaded ? Inherited.GetValue(instance, _ => loaded) : null;
    }

    static BossInheritance GetOrCreateInherited(InstanceState instance)
    {
        if (Inherited.TryGetValue(instance, out var cached)) return cached;
        return Inherited.GetValue(instance, _ => LoadInherited(instance) ?? new BossInheritance());
    }

    static void SaveInherited(InstanceState instance, BossInheritance inheritance)
    {
        if (inheritance.Essences.Count == 0)
        {
            inheritance.Applied = 0;
            instance.ContentState.TryRemove(CrystalSaveKey, out _);
            return;
        }
        inheritance.Applied = Math.Clamp(inheritance.Applied, 0, inheritance.Essences.Count);
        instance.ContentState[CrystalSaveKey] = JsonSerializer.Serialize(new SavedBossInheritance([.. inheritance.Essences], inheritance.Applied));
    }

    static bool CarriesInheritedEssences(SpawnedMonster monster) =>
        monster.Mods.AppliedSources.Contains(CrystalCarrier, StringComparer.Ordinal);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> AreaBossIds = new();

    /// <summary>The area's own boss varieties (WorldAreas Bosses_MonsterVarietiesKeys): the map boss is named there even
    /// when it has no big life bar — Mesa's Oak the Mighty has BossHealthBar 0, so the bar alone misses it.</summary>
    static HashSet<string> BossIdsOf(Player conn) => AreaBossIds.GetOrAdd(conn.Layout.Id, id =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!ClientTables.Has("WorldAreas") || !ClientTables.Has("MonsterVarieties")) return set;
        var varieties = ClientTables.Table("MonsterVarieties");
        foreach (var area in ClientTables.Table("WorldAreas"))
            if (area.Text("Id") == id)
                foreach (int row in area.Ints("Bosses_MonsterVarietiesKeys"))
                    if (row >= 0 && row < varieties.Count && varieties[row].Text("Id") is { Length: > 0 } vid)
                        set.Add(vid);
        return set;
    });

    internal static bool IsMapBoss(Player conn, MonsterCatalog.Variety? v) =>
        v is not null && (BossIdsOf(conn).Contains(v.Id) || v.BossHealthBar || MapScarabBosses.IsBoss(v));

    /// <summary>The essence's display mod (Essences Display_Monster_ModsKey), the row that names the essence on the
    /// monster's hover; −1 when none. The catalogue keeps the stat mods only, so it is read here for the inheritance.</summary>
    static int EssenceDisplayMod(int row) =>
        ClientTables.Has("Essences") && ClientTables.Table("Essences").Row(row)?.IntOrNull("Display_Monster_ModsKey") is int display
            ? display : -1;

    /// <summary>A slain released rare hands X random essences to the map boss (X = the stat's value, 1 for Crystal
    /// Resonance). Called once per rare kill, after the reward gate. The modifiers are applied to the live boss by the
    /// tick (it may still be held back far from the player).</summary>
    static void InheritBossEssences(Player conn, Monolith monolith)
    {
        if (MapModsOf(conn) is not { } mods) return;
        int count = mods.Get(Stat.MapEssenceXModsInheritedByMapBoss);
        if (count <= 0 || monolith.Essences.Count == 0) return;
        var inh = GetOrCreateInherited(conn.Instance);
        var random = AreaRng(conn);
        lock (inh)
        {
            for (int i = 0; i < count; i++)
                inh.Essences.Add(monolith.Essences[random.Next(monolith.Essences.Count)]);
            SaveInherited(conn.Instance, inh);
        }
        Console.WriteLine($"[map-content] essence Crystal Resonance: map boss inherits {count} essence mod(s) from slain 0x{monolith.Monster:x}");
    }

    /// <summary>A slain map boss drops every pending inherited essence (including batches not yet applied by the tick;
    /// the wiki: the unique boss that carries the essence modifier drops the corresponding essence). Runs before the
    /// monolith reward gate; previewing the drops leaves the state pending and OnAward clears it once.</summary>
    static void BossEssenceDrops(DropRoll roll)
    {
        if (roll.Monster.Rarity != MonsterRarity.Unique || roll.Player.Instance is not { } instance
            || !roll.Player.Area.Monsters.TryGetValue(roll.Monster.ObjectId, out var boss)
            || GetInherited(instance) is not { } inh) return;
        int[] pending;
        lock (inh)
        {
            if (inh.Essences.Count == 0) return;
            bool carrier = CarriesInheritedEssences(boss);
            if (!carrier && (inh.Applied > 0 || !IsMapBoss(roll.Player, boss.Variety))) return;
            pending = [.. inh.Essences];
        }
        for (int i = 0; i < pending.Length; i++)
            if (MapEssenceCatalog.Find(pending[i]) is { } essence) roll.Items.Add(essence.Item);
        Console.WriteLine($"[map-content] essence Crystal Resonance: map boss 0x{roll.Monster.ObjectId:x} drops {pending.Length} inherited essence(s)");
        bool settled = false;
        roll.OnAward(() =>
        {
            if (settled) return;
            settled = true;
            lock (inh)
            {
                RemoveInheritedPrefix(instance, inh, pending);
                if (inh.Essences.Count == 0)
                {
                    inh.Applied = 0;
                    SaveInherited(instance, inh);
                    boss.Mods = boss.Mods with { AppliedSources = [.. boss.Mods.AppliedSources.Where(s => s != CrystalCarrier)] };
                }
            }
        });
    }

    static void RemoveInheritedPrefix(InstanceState instance, BossInheritance inh, int[] dropped)
    {
        if (inh.Essences.Count >= dropped.Length && inh.Essences.Take(dropped.Length).SequenceEqual(dropped))
        {
            inh.Essences.RemoveRange(0, dropped.Length);
            inh.Applied = Math.Max(0, inh.Applied - dropped.Length);
        }
        else if (inh.Essences.SequenceEqual(dropped))
        {
            inh.Essences.Clear();
            inh.Applied = 0;
        }
        SaveInherited(instance, inh);
    }

    /// <summary>Applies the pending inherited essences to the live map boss, then publishes the change: its mods (name
    /// plate), maximum life scaled by the modifiers, life recovered to full (the wiki), attack and speed, and the
    /// instance record later clients are created from. One of several map bosses takes them all.</summary>
    static async Task ApplyBossEssences(Player conn, BossInheritance inh)
    {
        uint bossId = 0, life = 0;
        List<(uint Key, int Value)>? client = null;
        byte[]? magic = null;
        SpawnedMonster? boss = null;
        bool changed = false;
        bool removed = false;
        lock (inh)
        {
            if (inh.Applied >= inh.Essences.Count) return;
            foreach (var (id, m) in conn.Area.Monsters)
            {
                if (m.Dead || m.Rarity != MonsterRarity.Unique
                    || (inh.Applied > 0 ? !CarriesInheritedEssences(m) : !IsMapBoss(conn, m.Variety))) continue;
                boss = m;
                bossId = id;
                break;
            }
            if (boss is null) return; // held back until the player comes near; a later tick applies them
            var random = AreaRng(conn);
            while (inh.Applied < inh.Essences.Count)
            {
                int row = inh.Essences[inh.Applied];
                if (MapEssenceCatalog.Find(row) is not { } essence)
                {
                    inh.Essences.RemoveAt(inh.Applied);
                    removed = true;
                    continue;
                }
                // The stat mods plus the essence-named display mod, so the inherited essence shows on the boss's hover.
                var (mods, stats) = TormentCatalog.Roll(essence.MonsterMods.Append(EssenceDisplayMod(essence.Row)).Where(r => r >= 0), random);
                if (mods.Count == 0)
                {
                    inh.Essences.RemoveAt(inh.Applied);
                    removed = true;
                    continue;
                }
                inh.Applied++;
                var before = boss.Effects;
                uint oldLife = boss.MaxLife;
                boss.Mods = boss.Mods with { Mods = [.. boss.Mods.Mods, .. mods], Effects = boss.Mods.Effects.Combine(stats) };
                int scale = boss.Effects.MaxLife(100000);
                if (scale != before.MaxLife(100000))
                    boss.MaxLife = (uint)Math.Clamp((long)oldLife * scale / Math.Max(1, before.MaxLife(100000)), 1, uint.MaxValue);
                boss.Life = boss.MaxLife; // the wiki: a boss that already took damage recovers its life
                if (boss.Attack is { } attack)
                    boss.Attack = attack with
                    {
                        Damage = MonsterModEffects.AddedTo(attack.Damage, stats),
                        Seconds = before.AttackSeconds(attack.Seconds, stats.GetValueOrDefault(Stat.AttackSpeedPlusPct)),
                    };
                changed = true;
            }
            if (!changed && !removed) return;
            if (changed) InvalidateRemnantAuraRoster(conn.Area);
            if (changed && !CarriesInheritedEssences(boss))
                boss.Mods = boss.Mods with { AppliedSources = [.. boss.Mods.AppliedSources, CrystalCarrier] };
            SaveInherited(conn.Instance, inh);
            if (!changed) return;
        }
        life = boss!.Life;
        client = [(Stat.MaximumLife, (int)Math.Min(int.MaxValue, boss.MaxLife)), (Stat.MovementVelocityPlusPct, boss.Effects.MovementPct)];
        if (boss.Attack is { } a) client.AddRange(a.Stats());
        if (conn.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin))
        {
            var keys = client.Select(c => c.Key).ToHashSet();
            conn.Instance.World.MonsterOrigins[bossId] = origin with
            {
                Object = origin.Object with
                {
                    Mods = boss.Mods.Mods,
                    Life = boss.MaxLife,
                    Stats = [.. (origin.Object.Stats ?? []).Where(s => !keys.Contains(s.Key)), .. client],
                },
            };
            var w = new BlobWriter();
            MagicProperties.Write(w, (byte)boss.Rarity, identified: true, boss.Mods.Mods, boss.Mods.NameWords, origin.Object.Name);
            w.U8(0);
            magic = InstanceEntities.ComponentUpdate(bossId, 2, w.ToArray());
        }
        if (magic is not null)
            await SendWorldRecord(conn, bossId, magic, $"essence boss 0x{bossId:x} inherited mods");
        await SendWorldRecord(conn, bossId, InstanceEntities.StatsUpdate(bossId, client!), null);
        await SendWorldRecord(conn, bossId, InstanceProtocol.LifeUpdate(bossId, life), null);
    }
}