using System.Globalization;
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
///   so late joiners and re-entrants instantiate directly in <c>create_transitioned</c>
///   (<c>death_boss_hover_idle_01</c>).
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
    internal const string DoedreSewerDeath = "Metadata/Monsters/Doedre/DoedreSewer/DoedreSewerDeath";

    const string PendingSpectralPrefix = "spectral-pending:";
    internal static readonly string PendingSpectralFlag = Quests.InstanceFlag("spectral-death-pending");
    static readonly RuleTable<InstanceState, HashSet<string>> ActiveSpectralTimers = new();
    static readonly RuleTable<InstanceState, HashSet<string>> InFlightSpectral = new();

    static bool TryEnterInFlight(InstanceState instance, string type)
    {
        var set = InFlightSpectral.GetOrCreateValue(instance);
        lock (set) return set.Add(type);
    }

    static void ExitInFlight(InstanceState instance, string type)
    {
        if (InFlightSpectral.TryGetValue(instance, out var set))
            lock (set) set.Remove(type);
    }

    internal static string SpectralDeathClaimFlag(string objectType) =>
        Quests.InstanceFlag("spectral-death:" + objectType);

    static string BodyRemovedFlag(string objectType) =>
        Quests.InstanceFlag("spectral-body-removed:" + objectType);

    internal static bool HasDoedreDeathEvidence(InstanceState instance) =>
        instance.HasState(SpectralDeathClaimFlag(DoedreSewerDeath))
        || instance.HasState(BodyRemovedFlag(DoedreSewerDeath))
        || instance.ContentState.ContainsKey(PendingSpectralKey(DoedreSewerDeath));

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

    static bool IsLiveViewer(Player player, GameArea area, InstanceState instance) =>
        !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
        && !player.Connection.WorldOutput.Closed
        && ReferenceEquals(player.Instance, instance) && ReferenceEquals(player.Area, area);

    static Player? LiveViewer(Player preferred, GameArea area, InstanceState instance, HashSet<Player>? exclude = null)
    {
        if ((exclude is null || !exclude.Contains(preferred)) && IsLiveViewer(preferred, area, instance))
            return preferred;
        foreach (var peer in instance.PlayersSnapshot)
            if ((exclude is null || !exclude.Contains(peer)) && IsLiveViewer(peer, area, instance))
                return peer;
        return null;
    }

    static bool AreaHasViewer(GameArea area, InstanceState instance)
    {
        foreach (var peer in instance.PlayersSnapshot)
            if (ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea)
                return true;
        return false;
    }

    static async Task<bool> RemoveDeadBody(Player player, GameArea area, InstanceState instance, AreaFrames frames,
        SpawnedMonster monster, string spectralType)
    {
        uint bodyId = area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, monster)).Key;
        if (bodyId == 0 || !monster.Dead) return true;
        if (!CurrentGameWork) return false;

        HashSet<Player>? failed = null;
        bool sent = false;
        while (CurrentGameWork)
        {
            var viewer = LiveViewer(player, area, instance, failed);
            if (viewer is null) break;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                sent = await TrySendWorldRemoval(viewer, bodyId,
                    $"0x02bd {monster.Label}'s body leaves: spectral death replaces it");
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex))
            {
                sent = false;
            }
            finally { Program.ViewOf.Value = previousView; }
            if (sent) break;
            (failed ??= []).Add(viewer);
        }

        if (!sent)
        {
            if (failed is not null || AreaHasViewer(area, instance))
                return false;
            area.Delta.RemoveSharedObject(bodyId, InstanceProtocol.RemoveObject(bodyId));
        }

        instance.SetState(BodyRemovedFlag(spectralType));
        monster.CorpseConsumed = true;
        area.Monsters.Remove(bodyId);
        instance.World.MonsterOrigins.TryRemove(bodyId, out _);
        if (ReferenceEquals(player.Area, area)) player.ReleaseCorpseBody(bodyId, monster);
        foreach (var peer in frames.Players())
            if (ReferenceEquals(peer.Area, area)) peer.ReleaseCorpseBody(bodyId, monster);
        return true;
    }

    static SpawnedMonster? FindDeadBodyForSpectral(GameArea area, string areaId, string spectralType)
    {
        foreach (var (_, monster) in area.Monsters)
            if (monster.Dead && monster.Variety is { } v
                && SpectralDeathOf(areaId, v.Id) is { RemoveBody: true } spec
                && string.Equals(spec.ObjectType, spectralType, StringComparison.OrdinalIgnoreCase))
                return monster;
        return null;
    }

    static float DeathFacing(SpawnedMonster monster, double now)
    {
        float facing = monster.FacingRadians ?? (monster.Walk.KnownFacing(now) is { } dir
            ? MathF.Atan2(dir.X, -dir.Y) : monster.SpawnFacingRadians);
        return float.IsFinite(facing) ? facing : 0f;
    }

    static string PendingSpectralKey(string type) => PendingSpectralPrefix + type;

    static void SavePendingSpectral(InstanceState instance, string type, long dueUtcMs, (int X, int Y) at,
        float facing, bool removeBody, uint createdId)
    {
        int removeFlag = removeBody ? 1 : 0;
        instance.ContentState[PendingSpectralKey(type)] = string.Create(CultureInfo.InvariantCulture,
            $"{dueUtcMs}|{at.X}|{at.Y}|{facing:R}|{removeFlag}|{createdId}");
        instance.SetState(PendingSpectralFlag);
    }

    static void ClearPendingSpectral(InstanceState instance, string type)
    {
        instance.ContentState.TryRemove(PendingSpectralKey(type), out _);
        foreach (string key in instance.ContentState.Keys)
            if (key.StartsWith(PendingSpectralPrefix, StringComparison.Ordinal))
                return;
        instance.ClearState(PendingSpectralFlag);
    }

    static async Task SpawnSpectralScene(Player player, GameArea area, InstanceState instance, AreaFrames frames,
        SpawnedMonster? monster, (int X, int Y) at, float facing, string type, QuestObjectTypes.Info info,
        bool removeBody, long dueUtcMs, uint existingId = 0)
    {
        if (!CurrentGameWork || !QuestObject.CanSerialize(info.Components)) return;
        string claimFlag = SpectralDeathClaimFlag(type);
        if (instance.HasState(claimFlag))
        {
            ClearPendingSpectral(instance, type);
            return;
        }
        if (!TryEnterInFlight(instance, type)) return;
        try
        {
            if (instance.HasState(claimFlag))
            {
                ClearPendingSpectral(instance, type);
                return;
            }
            if (removeBody)
            {
                var body = monster ?? FindDeadBodyForSpectral(area, player.Layout.Id, type);
                if (body is not null && !await RemoveDeadBody(player, area, instance, frames, body, type))
                    return;
            }

            uint id = existingId != 0 && area.Objects.Has(existingId) ? existingId : 0;
            uint typeHash = InstanceEntities.ObjectTypeHash(type);
            var state2 = new QuestObject(
                at.X, at.Y, info.Components, Rotation: facing, TransitionState: 2) { Awake = true };
            byte[] state2Blob = state2.Blob();
            string label = monster?.Label ?? type.Split('/')[^1];
            Player preferred = player;

            if (id == 0)
            {
                if (LiveViewer(player, area, instance) is not null)
                {
                    id = instance.World.TakeObjectId();
                    var state1 = new QuestObject(
                        at.X, at.Y, info.Components, Rotation: facing, TransitionState: 1) { Awake = true };
                    HashSet<Player>? createFailed = null;
                    bool created = false;
                    while (CurrentGameWork)
                    {
                        var viewer = LiveViewer(preferred, area, instance, createFailed);
                        if (viewer is null) break;
                        var previousView = Program.ViewOf.Value;
                        Program.ViewOf.Value = null;
                        try
                        {
                            created = await SendWorldCreate(viewer, id,
                                () => InstanceEntities.CreateObject(id, typeHash, state1.Blob()),
                                $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) ({label} died)", wake: true);
                        }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex))
                        {
                            created = false;
                        }
                        finally { Program.ViewOf.Value = previousView; }
                        if (created)
                        {
                            preferred = viewer;
                            break;
                        }
                        (createFailed ??= []).Add(viewer);
                    }
                    if (!created) return;
                    // Record the created entity ID immediately so a Step-2 transition retry reuses it cleanly.
                    SavePendingSpectral(instance, type, dueUtcMs, at, facing, removeBody: false, createdId: id);
                }
                else if (!AreaHasViewer(area, instance))
                {
                    id = instance.World.TakeObjectId();
                    area.Objects.RecordSharedCreate(id, InstanceEntities.CreateObject(id, typeHash, state2Blob),
                        $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) (spectral hover idle)");
                    instance.SetState(claimFlag);
                    ClearPendingSpectral(instance, type);
                    return;
                }
                else
                {
                    return;
                }
            }

            byte[] state2Create = InstanceEntities.CreateObject(id, typeHash, state2Blob);

            int transitionable = QuestObject.TransitionableIndex(info.Components);
            if (transitionable < 0)
            {
                area.Objects.ReplaceCreate(id, state2Create,
                    $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) (spectral hover idle)");
                instance.SetState(claimFlag);
                ClearPendingSpectral(instance, type);
                return;
            }

            var trPacket = InstanceEntities.TransitionableUpdate(id, (byte)transitionable, 2);
            HashSet<Player>? transitionFailed = null;
            bool transitioned = false;
            while (CurrentGameWork)
            {
                var tv = LiveViewer(preferred, area, instance, transitionFailed);
                if (tv is null) break;
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = null;
                try
                {
                    transitioned = await SendWorldRecord(tv, id, () => trPacket,
                        $"0x02bc {type} 0x{id:x} spectral hover");
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(tv, ex))
                {
                    transitioned = false;
                }
                finally { Program.ViewOf.Value = previousView; }
                if (transitioned) break;
                (transitionFailed ??= []).Add(tv);
            }

            if (transitioned || (transitionFailed is null && !AreaHasViewer(area, instance)))
            {
                area.Objects.ReplaceCreate(id, state2Create,
                    $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) (spectral hover idle)");
                instance.SetState(claimFlag);
                ClearPendingSpectral(instance, type);
            }
        }
        finally { ExitInFlight(instance, type); }
    }

    static async Task<Player?> WaitForSpectralDue(Player preferred, GameArea area, InstanceState instance,
        long dueUtcMs)
    {
        HashSet<Player>? failed = null;
        while (CurrentGameWork)
        {
            var viewer = LiveViewer(preferred, area, instance, failed);
            if (viewer is null) return null;
            double remaining = (dueUtcMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0;
            if (remaining <= 0) return viewer;
            bool failedDelay = false;
            try { await AreaDelay(viewer, remaining); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex))
            {
                (failed ??= []).Add(viewer);
                failedDelay = true;
            }
            if (!failedDelay) return LiveViewer(viewer, area, instance, failed);
        }
        return null;
    }

    /// <summary>Spawns any delayed spectral death hover whose <see cref="AreaDelay"/> or <c>kill.Later</c> was dropped
    /// by a module hot-reload or output rejection, using the deadline, cell, and facing persisted in
    /// <see cref="InstanceState.ContentState"/>.</summary>
    internal static async Task ReconcilePendingSpectralDeaths(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea
            || !player.Connection.PlayerSent || player.Paused) return;
        if (player.Instance is not { } instance || !instance.HasState(PendingSpectralFlag)
            || !IsMonsterRunner(player)) return;
        List<(string Type, string Raw)> pending = [];
        foreach (var (key, raw) in instance.ContentState)
            if (key.StartsWith(PendingSpectralPrefix, StringComparison.Ordinal))
                pending.Add((key[PendingSpectralPrefix.Length..], raw));
        if (pending.Count == 0)
        {
            instance.ClearState(PendingSpectralFlag);
            return;
        }
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (type, raw) in pending)
        {
            if (ActiveSpectralTimers.TryGetValue(instance, out var active))
                lock (active) if (active.Contains(type)) continue;
            string[] parts = raw.Split('|');
            if ((parts.Length is < 4 or > 6)
                || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long dueUtcMs)
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
                || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float facing))
            {
                ClearPendingSpectral(instance, type);
                continue;
            }
            bool removeBody = parts.Length >= 5 && parts[4] == "1";
            uint createdId = parts.Length == 6
                && uint.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint parsedId)
                ? parsedId : 0;
            if (nowUtcMs < dueUtcMs) continue;
            if (Resolve(type) is not var (resolvedType, info))
            {
                ClearPendingSpectral(instance, type);
                continue;
            }
            await SpawnSpectralScene(player, player.Area, instance, player.Frames, null, (x, y),
                float.IsFinite(facing) ? facing : 0f, resolvedType, info, removeBody, dueUtcMs, createdId);
        }
    }

    /// <summary>GameEvents.Kill: spawns the Brute gore burst and/or the Unholy Trio spectral death hover where the boss
    /// fell. Each object is created in state 1 and stepped to state 2 (S→C 0x2bc) so the client runs
    /// <c>on_transition</c>, while spectral death hovers also replace their retained create packet with state 2 for
    /// re-entrants.</summary>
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
                var obj = new QuestObject(
                    at.X, at.Y, burstInfo.Components, Rotation: 0, TransitionState: 1) { Awake = true };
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
            float facing = DeathFacing(monster, AreaTime(player));
            // Persist deadline, cell, facing, and body-removal intent synchronously on kill so hot-reload before
            // kill.Later runs (e.g. projectile kills) still reconciles the spectral hover and Doedre defeat evidence.
            long dueUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                + (long)Math.Round(spectral.DelaySeconds * 1000);
            int removeFlag = spectral.RemoveBody ? 1 : 0;
            instance.ContentState.TryAdd(PendingSpectralKey(spectralType),
                string.Create(CultureInfo.InvariantCulture, $"{dueUtcMs}|{at.X}|{at.Y}|{facing:R}|{removeFlag}"));
            instance.SetState(PendingSpectralFlag);
            kill.Later(async () =>
            {
                if (!CurrentGameWork) return;
                double remaining = (dueUtcMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0;
                if (remaining > 0)
                {
                    _ = SpawnDelayed();
                    async Task SpawnDelayed()
                    {
                        var active = ActiveSpectralTimers.GetOrCreateValue(instance);
                        lock (active) active.Add(spectralType);
                        try
                        {
                            var anchor = await WaitForSpectralDue(player, area, instance, dueUtcMs);
                            if (anchor is null) return;
                            await SpawnSpectralScene(anchor, area, instance, frames, monster, at, facing,
                                spectralType, spectralInfo, spectral.RemoveBody, dueUtcMs);
                        }
                        finally
                        {
                            lock (active) active.Remove(spectralType);
                        }
                    }
                    return;
                }
                await SpawnSpectralScene(player, area, instance, frames, monster, at, facing,
                    spectralType, spectralInfo, spectral.RemoveBody, dueUtcMs);
            });
        }
    }
}
