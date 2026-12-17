using GameServer.Core;
using GameServer.Modding;

namespace GameServer.Modules.Abyss;

/// <summary>
/// Zorath, Vile Assembled (<c>AbyssPinnacleBoss</c>) in The Lightless Hollow (WorldAreas <c>AbyssLeagueBoss3</c>, level 84).
/// <list type="bullet">
/// <item>The Atlas node or the four Eyes open the Hollow without consuming items. The owner
/// sockets them at the skull. Only a successful resurrection consumes the set.</item>
/// <item>At half life Zorath is immune for a while. The wiki names the phase but not what happens in it.</item>
/// </list>
/// Drops (the Eyes from the Liches and Catarina, Zorath's unique) are <c>drop_boss_pools</c> rows in
/// <c>sql/updates/pending_world/6_abyss_zorath.sql</c>.
/// </summary>
static class AbyssZorath
{
    internal const string Arena = "AbyssLeagueBoss3";
    const string Boss = "Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss";
    const string DonePhaseKey = "Abyss.ZorathHalfLifeDone";
    const ushort InvulnerabilityBuffRow = 7; // BuffDefinitions#7 god_mode ("Invulnerability")
    const int HalfLifePercent = 50;
    // ESTIMATED: how long the half-life immunity lasts. The wiki gives no duration; Crystal Phylactery totems
    // (MonsterVarieties 10646, the area's own monster list) fire beams in that phase, which the server does not spawn yet.
    const double ImmunitySeconds = 15;

    static readonly string[] Eyes =
    [
        "Metadata/Items/MapFragments/AbyssPinnacleKeyMurderous",   // Eye of Malevolence
        "Metadata/Items/MapFragments/AbyssPinnacleKeySearching",   // Eye of Authority
        "Metadata/Items/MapFragments/AbyssPinnacleKeyHypnotic",    // Eye of the Inevitable
        "Metadata/Items/MapFragments/AbyssPinnacleKeyGhastly",     // Eye of the Endless
    ];

    sealed class Phase { public double Until; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, Phase> Running = new();
    sealed class BossId { public uint Id; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, BossId> BossIds = new();

    /// <summary><see cref="GameEvents.MapOpening"/>: allow the empty Hollow node or the four different Eyes.</summary>
    public static void Opening(MapOpening request)
    {
        if (request.Campaign) return;
        // MapDeviceRecipes row 73 lists a dummy item (a single Ethereal Blade) that the device's own recipe match
        // opens the Hollow with; only the four Eyes may.
        if (request.Opening is { } checkedOpening)
        {
            if (checkedOpening.Area.Id == Arena && !IsEyeSet(request))
            {
                request.Opening = null;
                request.Reason = "These items do not open an area.";
                return;
            }
            // An Atlas anomaly opens for any inputs (it consumes none); whichever module's handler ran first, the four
            // Eyes win over it, so the recipe does not depend on module load order.
            if (checkedOpening.ContentData?.ContainsKey("atlas.anomalyId") != true || !IsEyeSet(request)) return;
            request.Opening = null;
            request.ConsumeSlots = null;
        }
        if (AreaTransitionCatalog.HashOf(Arena) is not { } hash) return;
        if (!ServerLevels.IsSupported(Arena)) { request.Reason = ServerLevels.UnsupportedMessage; return; }
        var rows = ClientTables.Table("WorldAreas").Where(r => r.Text("Id") == Arena).ToList();
        if (rows.Count == 0) return;
        var row = rows[0];
        if (!IsEyeSet(request))
        {
            if (request.Slots.Count != 0 || request.Target == 0) return;
            if (request.Target != hash && !ClientTables.Table("MapDeviceRecipes").Any(recipe =>
                recipe.IntOrNull("WorldArea") == row.Index && recipe.IntOrNull("AtlasNode") is int node
                && ClientTables.Table("AtlasNode").Any(n => n.Index == node && n.Int("HASH16") == request.Target))) return;
        }
        var area = new MapDevice.MapArea(hash, Arena, row.Text("Name") ?? "The Lightless Hollow", 0)
        {
            Level = row.IntOrNull("AreaLevel") ?? 84,
            IsMapArea = true,
            IsUniqueMapArea = true,
        };
        request.Opening = new MapDevice.Opening(area, MapMods.None, request.Slots.Count == 0 ? 0 : request.Slots[0].BaseRow)
            { PortalVariation = MapDevices.RecipePortalVariation(row.Index) };
        request.ConsumeSlots = [];
        request.Reason = "";
    }

    static bool IsEyeSet(MapOpening request) =>
        request.Slots.Count == Eyes.Length && !request.Slots.Any(s => s.IsMap)
        && Eyes.All(eye => request.Slots.Any(s => s.BaseId == eye))
        && request.Slots.Select(s => s.BaseId).Distinct().Count() == Eyes.Length;

    /// <summary><see cref="GameEvents.AreaTick"/>: the half-life immunity, stepped by the connection that runs the
    /// area's monsters. The gate is set on the first tick in the arena, before anyone can reach the boss.</summary>
    public static Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !IsMonsterRunner(player)
            || player.Instance.ContentState.ContainsKey(DonePhaseKey)) return Task.CompletedTask;
        // The boss's id is found by one scan, then looked up directly: this runs every arena tick until the phase is done.
        var cached = BossIds.GetOrCreateValue(player.Area);
        if (cached.Id == 0 || !player.Area.Monsters.TryGetValue(cached.Id, out var boss) || boss.Variety?.Id != Boss)
        {
            var scan = player.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Boss);
            if (scan.Value is null) return Task.CompletedTask;
            cached.Id = scan.Key;
            boss = scan.Value;
        }
        if (!boss.Hostile || boss.Dead || boss.Life == 0) return Task.CompletedTask;
        var found = new KeyValuePair<uint, SpawnedMonster>(cached.Id, boss);
        var gate = boss.LifePhases ??= NewGate(player);
        double now = AreaTime(player);
        if (gate.Active)
        {
            if (!Running.TryGetValue(boss, out var phase) || now >= phase.Until)
            {
                gate.Finish();
                Running.Remove(boss);
                player.Instance.ContentState.TryAdd(DonePhaseKey, "1");
                player.Area.Buffs.Clear(found.Key, InvulnerabilityBuffRow, found.Key);
            }
        }
        else if (gate.Begin(boss.Life, boss.MaxLife))
        {
            Running.AddOrUpdate(boss, new Phase { Until = now + ImmunitySeconds });
            player.Area.Buffs.Set(found.Key, new(InvulnerabilityBuffRow, found.Key));
        }
        return Task.CompletedTask;
    }

    // A boss restored after the phase ran (the instance outlived its monsters) skips it, as Arakaali's does.
    static LifePhaseGate NewGate(Player player)
    {
        var gate = new LifePhaseGate([HalfLifePercent]);
        if (player.Instance.ContentState.ContainsKey(DonePhaseKey)) { gate.Begin(0, 1); gate.Finish(); }
        return gate;
    }
}
