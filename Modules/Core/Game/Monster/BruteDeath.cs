using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>
/// Boss death replacement scenes:
/// - The Brute's gore burst (Brutus, Kole, the Penitentiary Incarcerator, Reassembled Brutus and Bazur): the client's
///   own model plays its death without leaving a body, and <c>BruteDeathExplosion*.ot</c> plays the gore burst at the
///   kill position.
/// - The Act 6–8 Unholy Trio spectral death hovers (<c>ShavronneTowerDeath</c>, <c>Maligaro2Death</c>,
///   <c>DoedreSewerDeath</c>): created untransitioned (state 1) and transitioned to state 2 so <c>on_transition</c>
///   plays <c>death_boss_hover_01</c> + <c>spectral_death_hover/rig.ao</c>, while <c>Area.Objects</c> retains state 2
///   so late joiners and re-entrants instantiate directly in <c>create_transitioned</c> (<c>death_boss_hover_idle_01</c>).
/// </summary>
static class BruteDeath
{
    const string Burst = "Metadata/Effects/Spells/monsters_effects/brute_death/BruteDeathExplosion";
    const string BurstStandalone = "Metadata/Effects/Spells/monsters_effects/brute_death/BruteDeathExplosionStandalone";
    const string TowerBurst = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTower";
    const string TowerMapBurst = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTowerMap";
    const string TowerMapBurstStandalone = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/BruteDeathExplosionTowerMapStandalone";

    const string ShavronneTowerDeath = "Metadata/Effects/Spells/monsters_effects/brute_death_tower/ShavronneTowerDeath";
    const string Maligaro2Death = "Metadata/Monsters/Maligaro/Maligaro2Death";
    const string DoedreSewerDeath = "Metadata/Monsters/Doedre/DoedreSewer/DoedreSewerDeath";

    sealed record SpectralDeathSpec(string ObjectType, double DelaySeconds, bool RemoveBody);

    static SpectralDeathSpec? SpectralDeathOf(string areaId, string varietyId) => (areaId, varietyId) switch
    {
        ("2_6_7_2", "Metadata/Monsters/Brute/BruteTower") => new(ShavronneTowerDeath, 0.86, RemoveBody: false),
        ("2_7_5_map", "Metadata/Monsters/Maligaro/Maligaro2") => new(Maligaro2Death, 0.0, RemoveBody: true),
        ("2_8_2_2", "Metadata/Monsters/Doedre/DoedreSewers") => new(DoedreSewerDeath, 0.0, RemoveBody: true),
        _ => null,
    };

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

    // The object types are keyed as the .ot paths were written; look the object up once, ignoring case.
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

    static Player? LiveViewer(Player preferred, GameArea area, InstanceState instance) =>
        !preferred.Closed && !preferred.LeavingArea && !preferred.Connection.WorldOutput.Closed
        && ReferenceEquals(preferred.Area, area)
            ? preferred
            : LiveAreaPlayer(preferred, instance) is { } live
                && ReferenceEquals(live.Area, area) && !live.Connection.WorldOutput.Closed
                ? live : null;

    static async Task RemoveDeadBody(Player player, GameArea area, InstanceState instance, AreaFrames frames, SpawnedMonster monster)
    {
        uint bodyId = area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, monster)).Key;
        if (bodyId == 0 || !monster.Dead) return;
        monster.CorpseConsumed = true;
        area.Monsters.Remove(bodyId);
        instance.World.MonsterOrigins.TryRemove(bodyId, out _);
        if (ReferenceEquals(player.Area, area)) player.ReleaseCorpseBody(bodyId, monster);
        foreach (var peer in frames.Players())
            if (ReferenceEquals(peer.Area, area)) peer.ReleaseCorpseBody(bodyId, monster);
        if (CurrentGameWork && LiveViewer(player, area, instance) is { } viewer)
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                await SendWorldRemoval(viewer, bodyId,
                    $"0x02bd {monster.Label}'s body leaves: spectral death replaces it");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        else
        {
            area.Objects.RecordDirect(bodyId, InstanceProtocol.RemoveObject(bodyId), AreaDelta.Kind.Remove, player);
        }
    }

    static async Task SpawnSpectralScene(Player player, GameArea area, InstanceState instance, AreaFrames frames,
        SpawnedMonster monster, (int X, int Y) at, string type, QuestObjectTypes.Info info, bool removeBody)
    {
        if (!CurrentGameWork || !QuestObject.CanSerialize(info.Components)) return;
        string claimFlag = Quests.InstanceFlag("spectral-death:" + type);
        if (!instance.SetState(claimFlag)) return;
        if (removeBody)
            await RemoveDeadBody(player, area, instance, frames, monster);

        uint id = instance.World.TakeObjectId();
        uint typeHash = InstanceEntities.ObjectTypeHash(type);
        var state2 = new QuestObject(at.X, at.Y, info.Components, Rotation: 0, TransitionState: 2) { Awake = true };
        byte[] state2Create = InstanceEntities.CreateObject(id, typeHash, state2.Blob());
        if (LiveViewer(player, area, instance) is { } viewer)
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                var state1 = new QuestObject(at.X, at.Y, info.Components, Rotation: 0, TransitionState: 1) { Awake = true };
                bool created = await SendWorldCreate(viewer, id,
                    () => InstanceEntities.CreateObject(id, typeHash, state1.Blob()),
                    $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) ({monster.Label} died)", wake: true);
                int transitionable = QuestObject.TransitionableIndex(info.Components);
                if (created && transitionable >= 0 && CurrentGameWork && !viewer.Closed && !viewer.LeavingArea
                    && ReferenceEquals(viewer.Area, area))
                {
                    await SendWorldRecord(viewer, id, InstanceEntities.TransitionableUpdate(id, (byte)transitionable, 2),
                        $"0x02bc {type} 0x{id:x} spectral hover");
                }
                if (created)
                    area.Objects.ReplaceCreate(id, state2Create,
                        $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) (spectral hover idle)");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        else
        {
            area.Objects.RecordSharedCreate(id, state2Create,
                $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) (spectral hover idle)");
        }
    }

    /// <summary>GameEvents.Kill: spawns the Brute gore burst and/or the Unholy Trio spectral death hover where the boss
    /// fell. Each object is created in state 1 and stepped to state 2 (S→C 0x2bc) so the client runs <c>on_transition</c>,
    /// while spectral death hovers also replace their retained create packet with state 2 for re-entrants.</summary>
    public static void Killed(KillContext kill)
    {
        var player = kill.Player;
        var at = kill.At;
        if (BurstOf(kill.VarietyId) is { } burst && Resolve(burst) is var (burstType, burstInfo))
        {
            kill.Later(async () =>
            {
                if (player.Closed || player.LeavingArea) return;
                uint id = player.TakeObjectId();
                var obj = new QuestObject(at.X, at.Y, burstInfo.Components, Rotation: 0, TransitionState: 1) { Awake = true };
                bool created = await SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(burstType), obj.Blob()),
                    $"0x02bb create {burstType} 0x{id:x} at ({at.X}, {at.Y}) ({kill.Monster.Label} died)", wake: true);
                int transitionable = QuestObject.TransitionableIndex(burstInfo.Components);
                if (!created || transitionable < 0 || player.Closed || player.LeavingArea) return;
                await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)transitionable, 2),
                    $"0x02bc {burstType} 0x{id:x} bursts");
            });
        }

        if (SpectralDeathOf(player.Layout.Id, kill.VarietyId) is { } spectral
            && Resolve(spectral.ObjectType) is var (spectralType, spectralInfo)
            && QuestObject.CanSerialize(spectralInfo.Components))
        {
            var area = player.Area;
            var instance = player.Instance;
            var frames = player.Frames;
            var monster = kill.Monster;
            kill.Later(async () =>
            {
                if (!CurrentGameWork) return;
                if (spectral.DelaySeconds > 0)
                {
                    _ = SpawnDelayed();
                    async Task SpawnDelayed()
                    {
                        try
                        {
                            await AreaDelay(player, spectral.DelaySeconds);
                            await SpawnSpectralScene(player, area, instance, frames, monster, at,
                                spectralType, spectralInfo, spectral.RemoveBody);
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                            or SocketException or OperationCanceledException) { }
                    }
                    return;
                }
                await SpawnSpectralScene(player, area, instance, frames, monster, at,
                    spectralType, spectralInfo, spectral.RemoveBody);
            });
        }
    }
}
