using System.Runtime.CompilerServices;
using GameServer.Core;

namespace GameServer.Modules.Deepwater;

/// <summary>Velka's server-sent voice lines (<c>NPCTextAudio Velka_*</c>, S→C 0x1c7), the boss kits' filter for staged
/// sub-steps the generic AI would play alone, and her per-skill barks on the monster action hook.</summary>
public static partial class DeepwaterVelka
{
    /// <summary>One line: its <c>NPCTextAudio</c> row and the <c>NPCs</c> row it names as speaker (810 riding Velka, 811
    /// Velka on foot, 789 Valerie).</summary>
    readonly record struct Line(ushort Row, ushort Npc);

    // Pools by the Id without its variant suffix ("Velka_Death" ← Velka_Death_Random, Velka_Death_2 …), and every line by Id.
    static Dictionary<string, Line[]> LinePools = new(StringComparer.Ordinal);
    static Dictionary<string, Line> LinesById = new(StringComparer.Ordinal);

    /// <summary>G: a pool's lines wait this long before that pool is heard again, and any two barks this long apart.</summary>
    const double BarkPoolCooldown = 40, BarkGap = 6;

    static void LoadSpeech()
    {
        var pools = new Dictionary<string, List<Line>>(StringComparer.Ordinal);
        var byId = new Dictionary<string, Line>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.Index < 0 || r.Index > ushort.MaxValue) continue;
            string? id = r.TextOrNull("Id");
            if (string.IsNullOrEmpty(id)) continue;
            if (!id.StartsWith("Velka_", StringComparison.Ordinal) && id != "Val_Wild_VelkaAllflameRetrieved") continue;
            // "_DNU" rows are marked do-not-use in the data.
            if (id.EndsWith("_DNU", StringComparison.Ordinal)) continue;
            int[] npcs = r.Has("NPCs") ? r.Ints("NPCs") : [];
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue) continue;
            var line = new Line((ushort)r.Index, (ushort)npcs[0]);
            byId.TryAdd(id, line);
            string key = PoolKey(id);
            if (!pools.TryGetValue(key, out var list)) pools[key] = list = [];
            list.Add(line);
        }
        LinePools = pools.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
        LinesById = byId;
    }

    // Velka_Death_Random / Velka_Death_2 → Velka_Death; Velka_Emerge_01_02 → Velka_Emerge; Velka_Transform_A stays.
    static string PoolKey(string id)
    {
        while (true)
        {
            int cut = id.LastIndexOf('_');
            if (cut <= 0) return id;
            string tail = id[(cut + 1)..];
            if (tail != "Random" && !(tail.Length > 0 && tail.All(char.IsAsciiDigit))) return id;
            id = id[..cut].TrimEnd('_');
        }
    }

    /// <summary>One line of a pool (or the line with that exact Id) from <paramref name="objectId"/>, to the party.</summary>
    static Task SayLine(Player player, uint objectId, string pool, uint delayMs = 0)
    {
        if (objectId == 0 || player.Closed || player.LeavingArea) return Task.CompletedTask;
        Line line;
        if (LinePools.TryGetValue(pool, out var lines) && lines.Length > 0) line = lines[AreaRng(player).Next(lines.Length)];
        else if (LinesById.TryGetValue(pool, out var exact)) line = exact;
        else return Task.CompletedTask;
        return DeepwaterBossActions.Say(player, objectId, line.Npc, line.Row, pool, delayMs);
    }

    /// <summary>Velka's death line: G, <c>Velka_Death_3/4</c> ("Cressie! No… I'm…sorry…") once Cressie has fallen, else
    /// <c>Velka_Death_Random/2</c> ("Nothin' ever dies…").</summary>
    static Task SayVelkaDeath(Player player, uint velkaId, bool cressieDead)
    {
        string[] ids = cressieDead ? ["Velka_Death_3", "Velka_Death_4"] : ["Velka_Death_Random", "Velka_Death_2"];
        string pick = ids[AreaRng(player).Next(ids.Length)];
        return LinesById.ContainsKey(pick) ? SayLine(player, velkaId, pick) : SayLine(player, velkaId, "Velka_Death");
    }

    /// <summary>Valerie's line when a player picks up Velka's Allflame (<c>Val_Wild_VelkaAllflameRetrieved</c>).</summary>
    internal static Task SayAllflameRetrieved(Player player) =>
        LinesById.TryGetValue("Val_Wild_VelkaAllflameRetrieved", out var line) && !player.Closed && !player.LeavingArea
            ? PlayerOf(player).Send(GameServer.Core.Protocol.Instance.InstanceNpcs.TextAudio(0, DeepwaterProgression.ValerieTutorialRow, line.Row),
                $"0x01c7 Valerie Val_Wild_VelkaAllflameRetrieved (NPCTextAudio {line.Row})")
            : Task.CompletedTask;

    // ---- kit filter & barks (MonsterKitHooks) ----

    // G8: staged sub-steps of the two kits the generic AI would play on their own (BossKits dump, level 83):
    // - Cressie: GAEelBossWaterSpitImpact (7764: the spit's impact, no animation pool, played as a 1.5 s melee swing),
    //   the water jet (8408 start: a 1 s wind-up alone; 8409/8410 sweeps: 26 GSEelBossWaterJetHit children each aimed at
    //   the player, a hit every 0.13 s instead of a sweep), and the arena crash's swim and land (8412/8413: their clips
    //   played without the submerge and emerge that frame them, 8411/8414 are not in the kit).
    // - Velka: GAEelBossRiderBarnacleCascade1-4 (7773-7776: the cascade's geometry pieces, no animation pool, played as
    //   melee swings; their parent GTDeepwaterEelBossRiderBarnacleCascade is not in the kit) and GAEelBossRiderAnchorHit
    //   (7785: the Lightning Pull's anchor hit without its pull or DeepwaterEelBossRiderAnchor object).
    static readonly int[] CressieFiltered = [7764, 8408, 8409, 8410, 8412, 8413];
    static readonly int[] VelkaFiltered = [7773, 7774, 7775, 7776, 7785];

    static bool AllowKitEffect(MonsterCatalog.Variety variety, int effect, string? effectId) =>
        variety.Row switch
        {
            CressieRow => Array.IndexOf(CressieFiltered, effect) < 0,
            VelkaRow => Array.IndexOf(VelkaFiltered, effect) < 0,
            _ => true,
        };

    // The arena each boss of a run belongs to, for the action hook (a monster of another run or area is not in it).
    static readonly ConditionalWeakTable<SpawnedMonster, ArenaState> BarkOwners = new();

    static void RegisterBarks(SpawnedMonster m, ArenaState a) => BarkOwners.AddOrUpdate(m, a);

    /// <summary>The kit filter and the bark hook, for the module's lifetime (<c>DeepwaterModule.Load</c>).</summary>
    public static IDisposable RegisterHooks()
    {
        var filter = MonsterKitHooks.AddEffectFilter(AllowKitEffect);
        var barks = MonsterKitHooks.AddActionLifecycleObserver(OnBossAction);
        return new HookTokens(filter, barks);
    }

    sealed class HookTokens(IDisposable a, IDisposable b) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            a.Dispose();
            b.Dispose();
        }
    }

    // A monster action started (Game's swing, in the area's frame): one of the two bosses' skills may draw its bark. Every
    // other monster costs one row compare.
    static void OnBossAction(Player player, uint monsterId, SpawnedMonster monster, int effect,
        MonsterKitHooks.ActionLifecyclePhase phase, double now)
    {
        if (phase != MonsterKitHooks.ActionLifecyclePhase.Started) return;
        if (monster.Variety?.Row is not (CressieRow or VelkaRow)) return;
        if (!BarkOwners.TryGetValue(monster, out var a)) return;
        if (a.Phase is not (ArenaPhase.Phase1 or ArenaPhase.Phase2 or ArenaPhase.Enrage)) return;
        bool riding = a.Phase == ArenaPhase.Phase1;
        bool cressie = monster.Variety.Row == CressieRow;
        string? pool = cressie ? CressieBark(effect, riding) : VelkaBark(effect);
        if (pool is null) return;
        // Riding, Velka speaks from Cressie's object; on foot, from her own.
        uint speaker = riding ? a.CressieId : a.VelkaId;
        if (speaker == 0 || (!riding && a.VelkaDead)) return;
        lock (a.BarkGate)
        {
            if (now < a.NextBarkAt || now < a.BarkReadyAt.GetValueOrDefault(pool)) return;
            a.NextBarkAt = now + BarkGap;
            a.BarkReadyAt[pool] = now + BarkPoolCooldown;
        }
        _ = SayBark(player, speaker, pool);
    }

    static async Task SayBark(Player player, uint speaker, string pool)
    {
        try { await SayLine(player, speaker, pool); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    // Cressie's skills: riding, Velka's own calls (NPCs 810); dismounted, Velka commanding the eel (NPCs 811). The mapping
    // is by the lines' Ids (G).
    static string? CressieBark(int effect, bool riding) => effect switch
    {
        3957 => riding ? "Velka_WaterSpit" : null,          // MPSEelBossWaterSpit
        3955 => riding ? null : "Velka_LightningSpit",      // MPSEelBossLightningSpit
        7766 => riding ? "Velka_BodySlamEel" : "Velka_BodySlam", // GAEelBossBodySlam
        8425 => riding ? "Velka_LightningSurge" : null,     // EASEelBossLightningSurge
        7790 => riding ? null : "Velka_Bite",               // GAEelBossHeadSlam (bite_01)
        _ => null,
    };

    // Velka's own skills on foot (NPCs 811).
    static string? VelkaBark(int effect) => effect switch
    {
        8415 => "Velka_QuickLeap",        // EAAEelBossRiderQuickLeap
        460 => "Velka_Multistab",         // MAASEelBossRiderCombo (phase2_combo_01)
        8418 => "Velka_LightningBolt",    // EASEelBossRiderLightningBolt
        7772 => "Velka_DefensiveCurl",    // GAEelBossRiderClawRetaliate (phase2_defensive_curl_01)
        7777 => "Velka_CastWave",         // GSEelBossRiderExpandingWave
        7778 => "Velka_LightningLash",    // GSEelBossRiderLightningWhip
        7783 => "Velka_Arc",              // GSEelBossRiderLightningZap
        10392 => "Velka_BarnacleCascade", // GTDeepwaterEelBossRiderBarnacleCascade
        _ => null,
    };
}
