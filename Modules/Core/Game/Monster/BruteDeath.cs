using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>
/// The Brute's death (Brutus, Kole, the Penitentiary Incarcerator, Reassembled Brutus and Bazur): his body bursts into
/// gore. The client's own model plays its death without leaving a body, and the burst is a separate world object the
/// server creates where he died: <c>brute.ot</c> and the others preload it (<c>Monster preload_object_type = "BruteDeath"</c>),
/// and <c>BruteDeathExplosion.ot</c> is a Positioned/Animated/Transitionable object whose <c>on_transition</c> plays the
/// burst (<c>brute_death/rig.ao</c>, <c>brute_explodedeath</c>: the blood, the chunks, the gore sound) and stays at its
/// last frame. Without it the Brute vanished on death and left nothing behind.
/// </summary>
static class BruteDeath
{
    const string Burst = "Metadata/Effects/Spells/monsters_effects/brute_death/BruteDeathExplosion";
    const string BurstStandalone = "Metadata/Effects/Spells/monsters_effects/brute_death/BruteDeathExplosionStandalone";
    const string TowerBurst = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTower";
    const string TowerMapBurst = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTowerMap";
    const string TowerMapBurstStandalone = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTowerMapStandalone";

    /// <summary>The burst a Brute variety leaves (MonsterVarieties rows under <c>Metadata/Monsters/Brute/</c> whose type
    /// preloads BruteDeath), or null for any other monster. The standalone (no gibs) rigs go with the standalone types.</summary>
    internal static string? BurstOf(string varietyId)
    {
        if (!varietyId.StartsWith("Metadata/Monsters/Brute/", StringComparison.Ordinal)) return null;
        string name = varietyId["Metadata/Monsters/Brute/".Length..];
        bool standalone = name.Contains("Standalone", StringComparison.Ordinal);
        // Types with no BruteDeath preload: the elder clone, the atlas uber, the standalone Penitentiary Incarcerator.
        if (name is "MapBossBruteStandalone" or "MapBossBruteStandaloneAtlasUber" or "BruteTowerMapElder") return null;
        if (name.StartsWith("BruteTowerMap_", StringComparison.Ordinal))
            return standalone || name.EndsWith("Sentinel", StringComparison.Ordinal) ? TowerMapBurstStandalone : TowerMapBurst;
        if (name.StartsWith("BruteTower", StringComparison.Ordinal)) return TowerBurst;
        if (name.StartsWith("BossBrute", StringComparison.Ordinal) || name.StartsWith("MapBossBrute", StringComparison.Ordinal)
            || name.StartsWith("MapKole", StringComparison.Ordinal))
            return standalone ? BurstStandalone : Burst;
        return null;
    }

    static readonly Dictionary<string, (string Type, QuestObjectTypes.Info Info)?> Resolved = new(StringComparer.Ordinal);

    // The object types are keyed as the .ot paths were written; look the burst up once, ignoring case.
    static (string Type, QuestObjectTypes.Info Info)? Resolve(string type)
    {
        lock (Resolved)
        {
            if (Resolved.TryGetValue(type, out var known)) return known;
            (string, QuestObjectTypes.Info)? found = null;
            if (QuestObjectTypes.Find(type) is { } exact) found = (type, exact);
            else
                foreach (var (id, _) in ObjectTypes.All())
                    if (string.Equals(id, type, StringComparison.OrdinalIgnoreCase) && QuestObjectTypes.Find(id) is { } info)
                    {
                        found = (id, info);
                        break;
                    }
            if (found is null) Console.WriteLine($"[gateway] Brute death: no object type {type}");
            return Resolved[type] = found;
        }
    }

    /// <summary>GameEvents.Kill: the burst where the Brute died, created in its first state and then stepped to its second
    /// (S→C 0x2bc), so the client runs <c>on_transition</c> and plays the burst from its start; its last frame (the gore on
    /// the ground) stays. A create already transitioned would run <c>create_transitioned</c>, which skips to that last
    /// frame, and QuestObject writes no transitioning bit (0x80) as the shatter burst's own blob does.</summary>
    public static void Killed(KillContext kill)
    {
        if (BurstOf(kill.VarietyId) is not { } burst || Resolve(burst) is not var (type, info)) return;
        var player = kill.Player;
        var at = kill.At;
        kill.Later(async () =>
        {
            if (player.Closed || player.LeavingArea) return;
            uint id = player.TakeObjectId();
            var obj = new QuestObject(at.X, at.Y, info.Components, Rotation: 0, TransitionState: 1) { Awake = true };
            bool created = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
                $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) ({kill.Monster.Label} died)", wake: true);
            int transitionable = QuestObject.TransitionableIndex(info.Components);
            if (!created || transitionable < 0 || player.Closed || player.LeavingArea) return;
            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)transitionable, 2),
                $"0x02bc {type} 0x{id:x} bursts");
        });
    }
}
