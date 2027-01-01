using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>
/// Shared helpers for campaign Act 1–5 boss encounter controllers: timed ground effects (using <c>TakeObjectId()</c>),
/// <c>NoRewards</c> add spawning, invulnerability / Transitionable state updates, arena gate locking with per-player
/// diffed blocker/hull sync and safe cleanup, and zero-allocation target lookup. Every state container lives in a
/// <see cref="RuleTable{TKey, TValue}"/> so hot-reload clears everything cleanly with zero static player references.
/// </summary>
internal static class CampaignBossHelpers
{
    // The Shaman's Profane Thralls belong to the same heart phase as their summoner.
    public static void IncludeGuardSummons(GameArea area, HashSet<uint> guards)
    {
        if (guards.Count == 0) return;
        foreach (var (child, monster) in area.Monsters)
            if (!monster.Dead && monster.Hostile && monster.SummonerId is uint guard && guards.Contains(guard))
                guards.Add(child);
    }

    public static Player? LiveViewer(Player preferred, GameArea area)
    {
        if (ReferenceEquals(preferred.Area, area) && !preferred.Closed && !preferred.LeavingArea
            && preferred.Connection.PlayerSent && !Program.OutputEnded(preferred))
            return preferred;
        var instance = preferred.Instance;
        if (instance is null) return null;
        foreach (var p in instance.PlayersSnapshot)
            if (ReferenceEquals(p.Area, area) && !p.Closed && !p.LeavingArea
                && p.Connection.PlayerSent && !Program.OutputEnded(p))
                return p;
        return null;
    }

    public const string InvulnerableStatKey = "campaign_boss_invulnerable";
    public static readonly IReadOnlyDictionary<uint, int> CannotBeDamagedStats =
        new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };

    sealed class DeathStamp { public int Deaths; public int Epoch = -1; }

    static readonly RuleTable<Player, Dictionary<uint, bool>> SyncedGateStates = new();
    static readonly RuleTable<Player, HashSet<uint>> PresentedGates = new();
    static readonly RuleTable<InstanceState, QuestObjectTypes.AreaPlacements> CachedAreaPlacements = new();
    static readonly RuleTable<Player, DeathStamp> HandledPlayerDeaths = new();

    public const double BossHealOnDeathRadius = 160;

    public sealed record TimedEffect(uint Id, (int X, int Y) At, double Ends, string Model, float Scale = 1f);

    public sealed record ArenaGate(uint Id, string Type, string? Model, int X, int Y, float Rotation, float? Z,
        int TransitionableIndex, int Size, bool HasBlockage, byte LockedState, byte UnlockedState)
    {
        public bool Locked;
        /// <summary>The type's deserialized components, for the door's create (<see cref="GateCreate"/>).</summary>
        public IReadOnlyList<string> Components { get; init; } = [];
        /// <summary>Whether the gate placement is mirrored along local X (<c>Positioned</c> flags0 0x01).</summary>
        public bool Flipped { get; init; }
        /// <summary>Uniform <c>Positioned</c> scale from the placement (default 1).</summary>
        public float Scale { get; init; } = 1f;
    }

    public sealed record ArenaMarker(uint Id, string Key, string Type, int X, int Y, float Rotation, float? Z);

    /// <summary>Registers serializable arena marker placements (e.g. <c>TeleportMarkerSerialized1..4</c>,
    /// <c>AbberathJumpOut</c>) into <see cref="InstanceWorld.SceneObjects"/> under <paramref name="keyPrefix"/> so
    /// native entity-targeted client actions (<c>ActionType 724 ArakaaliHide</c>, <c>ActionType 704 AbberathHide</c>)
    /// receive real <c>Positioned</c> target entities. Idempotent across re-entry and hot-reload.</summary>
    public static List<ArenaMarker> RegisterSceneMarkers(InstanceState instance, string keyPrefix,
        IEnumerable<GlyphQuest.Placement> placements)
    {
        List<ArenaMarker> result = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var p in placements)
        {
            string key = $"{keyPrefix}{p.Type}:{p.X},{p.Y}";
            if (!seen.Add(key)) continue;
            if (instance.World.SceneObjects.TryGetValue(key, out var existing))
            {
                result.Add(new(existing.Id, key, existing.Type, existing.Object.GridX, existing.Object.GridY,
                    existing.Object.Rotation, existing.Object.Height));
                continue;
            }
            if (QuestObjectTypes.Find(p.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
                continue;
            string? model = info.OwnModel ? null : (string.IsNullOrEmpty(p.Model) ? info.Model : p.Model);
            uint id = instance.World.TakeObjectId();
            var obj = new QuestObject(p.X, p.Y, info.Components, p.Rotation, p.Z, model);
            instance.World.SceneObjects[key] = (id, p.Type, obj);
            result.Add(new(id, key, p.Type, p.X, p.Y, p.Rotation, p.Z));
        }
        return result;
    }

    /// <summary>Sends <c>CreateObject</c> (with wake + birth await) for any marker not yet present in the area's
    /// <c>Scenes</c> set, ensuring every observer has the marker entity before an action targets its object id.</summary>
    public static async Task<bool> BindSceneMarkers(Player player, IEnumerable<ArenaMarker> markers, string? log = null)
    {
        bool allBound = true;
        foreach (var marker in markers)
        {
            // Area.Objects survives Game hot-reload while module-local Scenes does not; avoid re-sending CreateObject.
            if (Scenes(player).Contains(marker.Id) || player.Area.Objects.Has(marker.Id))
            {
                Scenes(player).Add(marker.Id);
                continue;
            }
            if (!player.Instance.World.SceneObjects.TryGetValue(marker.Key, out var entry))
            {
                allBound = false;
                continue;
            }
            if (await SendWorldCreate(player, entry.Id,
                () => InstanceEntities.CreateObject(entry.Id, InstanceEntities.ObjectTypeHash(entry.Type), entry.Object.Blob()),
                log, wake: true))
                Scenes(player).Add(entry.Id);
            else
                allBound = false;
        }
        return allBound;
    }

    public static bool Alive(SpawnedMonster? m) => m is { Dead: false, Life: > 0 };

    public static double Distance((int X, int Y) a, (int X, int Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // SendMonsterAction requires a living actor. The area's first viewer can still be watching
    // after death. Use the instance snapshot so selecting a replacement doesn't allocate per order.
    internal static Player ActionActor(Player runner)
    {
        static bool CanAct(Player p) => p.PlayerLife > 0 && !p.Closed && !p.LeavingArea
            && !p.Paused && !p.RageRetired && p.PendingTransfer is null;

        if (CanAct(runner)) return runner;
        foreach (var peer in runner.Instance.PlayersSnapshot)
            if (ReferenceEquals(peer.Instance, runner.Instance) && CanAct(peer) && peer.Connection.PlayerSent
                && peer.Connection.WorldOutput is { Started: true, Closed: false })
                return peer;
        return runner;
    }

    public static Player[] ActivePlayers(Player runner) =>
        [.. runner.Frames.Players().Where(p => !p.Closed && !p.LeavingArea && p.Connection.PlayerSent
            && ReferenceEquals(p.Instance, runner.Instance))];

    public static bool CanReceiveQuestProgress(Player player) =>
        !player.Closed && !player.LeavingArea && player.Connection.PlayerSent && !HardcoreProgressBlocked(player);

    public static Player? NearestLivingTarget(Player runner, (int X, int Y) origin, double now, double maxRange = 140, uint? awakeId = null) =>
        MonsterPerception.NearestLiving(runner, runner.Frames.Players(), origin, now, maxRange,
            awakeId is uint mid ? p => MonsterShown(p, mid) && !MonsterAsleep(p, mid) : null);

    public static (int X, int Y) WalkableNear(Player runner, (int X, int Y) at) =>
        runner.Layout.Walkable is { } w && !w(at.X, at.Y) ? runner.Layout.Near(at) : at;

    public static (int X, int Y) RingSpot(Player runner, (int X, int Y) center, double angle, double radius)
    {
        int x = (int)Math.Round(center.X + Math.Cos(angle) * radius);
        int y = (int)Math.Round(center.Y + Math.Sin(angle) * radius);
        return WalkableNear(runner, (x, y));
    }

    public static QuestObjectTypes.AreaPlacements LoadAreaPlacements(string area, uint seed) =>
        new(area, seed, []);

    /// <summary>Cached per-instance <see cref="QuestObjectTypes.AreaPlacements"/> (loaded once per instance, never per tick).</summary>
    public static QuestObjectTypes.AreaPlacements AreaPlacements(Player runner) =>
        CachedAreaPlacements.GetValue(runner.Instance, _ => new(runner.Layout.Id, runner.Seed, []));

    public static string StartedFlag(string phaseKey) => Quests.InstanceFlag($"{phaseKey}-started");
    public static string PhaseFlag(string phaseKey, int index) => Quests.InstanceFlag($"{phaseKey}-phase-{index}");
    public static bool IsStarted(InstanceState instance, string phaseKey) => instance.HasState(StartedFlag(phaseKey));
    public static void MarkStarted(InstanceState instance, string phaseKey) => instance.SetState(StartedFlag(phaseKey));
    public static void MarkPhaseCompleted(InstanceState instance, string phaseKey, int completedIndex) =>
        instance.SetState(PhaseFlag(phaseKey, completedIndex));

    /// <summary>Synchronizes a boss's <see cref="LifePhaseGate"/> and <see cref="SpawnedMonster.EntranceGrace"/>
    /// against persisted <see cref="InstanceState"/> flags (and restored <see cref="SpawnedMonster.Life"/>) so
    /// <c>SavedMonster</c> portal re-entry never replays completed phases or traps the boss in entrance grace.</summary>
    public static int SyncSavedPhases(InstanceState instance, SpawnedMonster boss, string phaseKey, int[] thresholds)
    {
        boss.LifePhases ??= new(thresholds);
        int completed = 0;
        for (int i = 0; i < thresholds.Length; i++)
            if (instance.HasState(PhaseFlag(phaseKey, i)))
                completed = i + 1;
        if (completed == 0 && boss.MaxLife > 0 && boss.Life > 0 && boss.Life < boss.MaxLife)
        {
            double pct = 100.0 * boss.Life / boss.MaxLife;
            for (int i = 0; i < thresholds.Length; i++)
                if (pct < thresholds[i] - 1.0)
                    completed = i + 1;
        }
        if (completed > boss.LifePhases.Completed)
            AdvancePhases(boss.LifePhases, completed);
        if (instance.HasState(StartedFlag(phaseKey)) || boss.LifePhases.Completed > 0
            || (boss.MaxLife > 0 && boss.Life > 0 && boss.Life < boss.MaxLife))
        {
            boss.EntranceGrace = false;
            boss.Aggro = true;
        }
        return boss.LifePhases.Completed;
    }

    // Both a hit and Drowning can commit zero life before the client's final write.
    // Use the same life and area even if presentation already started the death.
    internal static async Task FinishCommittedDeath(Player player, GameArea area, int epoch,
        string label, DeathCause cause)
    {
        try { await PlayerDiedAtEpoch(player, label, epoch, cause, InstanceProtocol.DeathKindNormal, area); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
        // PlayerDied advances the epoch before sending the death screen. A failed
        // send still owes the same death's idempotent area hook.
        try { await OnPlayerDiedInBossArea(player, area, unchecked(epoch + 1)); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
    }

    /// <summary>Idempotent hook called on player death (and checked when <c>PlayerLife == 0</c>) so nearby living
    /// bosses carrying <c>BossHealOnPlayerDeath</c> (+10%) or <c>BossHealOnPlayerDeathMinor</c> (+5%) recover life.</summary>
    public static Task OnPlayerDiedInBossArea(Player player) => OnPlayerDiedInBossArea(player, null, 0);

    static async Task OnPlayerDiedInBossArea(Player player, GameArea? committedArea, int deathEpoch)
    {
        if (!CurrentGameWork || player.LeavingArea || player.PlayerLife != 0) return;
        if (committedArea is null ? player.Closed : !ReferenceEquals(player.Area, committedArea)
            || player.DeathNotificationEpoch != deathEpoch || player.IncomingHitEpoch != deathEpoch) return;
        var stamp = HandledPlayerDeaths.GetValue(player, _ => new());
        lock (stamp)
        {
            if (stamp.Deaths == player.PlayerDeaths && stamp.Epoch == player.DeathNotificationEpoch) return;
            stamp.Deaths = player.PlayerDeaths;
            stamp.Epoch = player.DeathNotificationEpoch;
        }
        // Only a verified committed death can finish the recovery after the socket closes.
        if (committedArea is null) await ApplyBossHealOnPlayerDeath(player);
        else await HealNearbyBosses(player);
    }

    /// <summary>Heals nearby alive hostile bosses carrying <see cref="BossMods.HealOnPlayerDeath"/> (+10% max life) or
    /// <see cref="BossMods.HealOnPlayerDeathMinor"/> (+5% max life) and broadcasts their updated life.</summary>
    public static Task ApplyBossHealOnPlayerDeath(Player player) =>
        !CurrentGameWork || player.Closed || player.LeavingArea ? Task.CompletedTask : HealNearbyBosses(player);

    static async Task HealNearbyBosses(Player player)
    {
        double now = AreaTime(player);
        var playerAt = player.Walk.Position(now);
        List<(uint Id, uint Life)> healed = [];
        foreach (var (id, m) in player.Area.Monsters.ToArray())
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.MaxLife == 0 || m.Life >= m.MaxLife || m.WorldHidden) continue;
            double fraction = BossMods.PlayerDeathHealFraction(m.Variety);
            if (fraction <= 0) continue;
            if (Distance(m.Walk.Position(now), playerAt) > BossHealOnDeathRadius) continue;
            uint gain = (uint)Math.Max(1, Math.Round(m.MaxLife * fraction));
            uint nextLife = (uint)Math.Min((ulong)m.MaxLife, (ulong)m.Life + gain);
            if (nextLife <= m.Life) continue;
            m.Life = nextLife;
            healed.Add((id, nextLife));
        }
        if (healed.Count == 0) return;
        var runner = !OutputEnded(player) ? player : player.Instance?.InGamePlayers()
            .FirstOrDefault(p => ReferenceEquals(p.Area, player.Area) && !OutputEnded(p));
        if (runner is null) return;
        foreach (var (id, life) in healed)
            await SendWorldRecord(runner, id, InstanceProtocol.LifeUpdate(id, life),
                $"[BossHealOnPlayerDeath] boss 0x{id:x} heals to {life}");
    }

    public static async Task<uint> SpawnTimedEffect(Player runner, List<TimedEffect> list, (int X, int Y) at,
        string aoPath, double ends, float scale = 1f, float rotation = 0f, bool fixedRotation = true, Func<bool>? still = null)
    {
        uint id = runner.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, aoPath)
        {
            Scale = scale,
            Rotation = rotation,
            Flags0 = fixedRotation ? EffectObject.FixedRotation : (byte)0,
        };
        var blob = obj.Blob();
        list.Add(new(id, at, ends, aoPath, scale));
        if (!await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            null, still, wake: true, awaitBirth: false))
        {
            list.RemoveAll(fx => fx.Id == id);
            return 0;
        }
        return id;
    }

    // Object endpoints follow their actors. For a rotating ray, update the free endpoint on the same beam.
    public static Task<uint> UpdateBeam(Player runner, uint beamId, uint fromId, (int X, int Y) from,
        uint toId, (int X, int Y) to, ushort row, Func<bool> current) =>
        UpdateBeam(runner, beamId, new BeamEffectObject(from.X, from.Y, fromId, to.X * BeamEffectObject.WorldPerCell,
            to.Y * BeamEffectObject.WorldPerCell, toId, row), current);

    public static async Task<uint> UpdateBeam(Player runner, uint beamId, BeamEffectObject beam, Func<bool> current)
    {
        if (beamId != 0)
        {
            await SendWorldRecord(runner, beamId, InstanceEntities.BeamUpdate(beamId, beam), null, still: current);
            return beamId;
        }
        uint id = runner.TakeObjectId();
        return await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), null,
            still: current, wake: true, awaitBirth: false) ? id : 0;
    }

    public static async Task ExpireEffects(Player runner, List<TimedEffect> list, double now)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].Ends > now) continue;
            uint id = list[i].Id;
            list.RemoveAt(i);
            await SendWorldRemoval(runner, id, null);
        }
    }

    public static async Task ClearAllEffects(Player runner, List<TimedEffect> list)
    {
        var copy = list.ToArray();
        list.Clear();
        foreach (var fx in copy)
            await SendWorldRemoval(runner, fx.Id, null);
    }

    public static Task<uint> SpawnAdd(Player runner, string varietyId, byte level, (int X, int Y) at,
        uint summonerId, HashSet<uint>? track = null, bool friendly = false, bool entranceGrace = false,
        MonsterRarity rarity = MonsterRarity.Normal, Func<bool>? ownedCurrent = null, bool? unrisen = null) =>
        SpawnAdd(runner, varietyId, level, at, summonerId, track, friendly, entranceGrace, rarity,
            ownedCurrent, unrisen, scripted: false, onAdmitted: null);

    public static async Task<uint> SpawnAdd(Player runner, string varietyId, byte level, (int X, int Y) at,
        uint summonerId, HashSet<uint>? track, bool friendly, bool entranceGrace,
        MonsterRarity rarity, Func<bool>? ownedCurrent, bool? unrisen, bool scripted, Action<uint>? onAdmitted)
    {
        if (Monsters.Find(varietyId) is not { Supported: true } v || !v.Id.Equals(varietyId, StringComparison.OrdinalIgnoreCase))
            return 0;
        var spot = WalkableNear(runner, at);
        uint id = await SpawnMonster(runner, v, level, rarity, spot.X, spot.Y,
            friendly: friendly, scripted: scripted, unrisen: unrisen,
            instanceOwned: true,
            owned: (mid, m) =>
            {
                m.NoRewards = true;
                m.SummonerId = summonerId;
                m.Aggro = !friendly;
                m.EntranceGrace = entranceGrace;
                track?.Add(mid);
                onAdmitted?.Invoke(mid);
            },
            ownedCurrent: ownedCurrent);
        return id;
    }

    public static async Task RetireMonsters(Player runner, IEnumerable<uint> ids)
    {
        List<uint>? removed;
        using (ProjectileMutation(runner))
            removed = RetireMonstersLocked(runner.Area, runner.Instance.World, ids);
        if (removed is null) return;
        foreach (uint id in removed)
            await SendWorldRemoval(runner, id, null);
    }

    internal static void RetireMonsters(GameArea area, InstanceWorld world, IEnumerable<uint> ids)
    {
        if (RetireMonstersLocked(area, world, ids) is not { } removed) return;
        foreach (uint id in removed)
            area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
    }

    static List<uint>? RetireMonstersLocked(GameArea area, InstanceWorld world, IEnumerable<uint> ids)
    {
        List<uint>? removed = null;
        foreach (uint id in ids.ToArray())
        {
            if (!area.Monsters.TryGetValue(id, out var m)) continue;
            m.NoRewards = true;
            m.Dead = true;
            m.CannotDie = false;   // else the Life setter keeps 1 and a dead monster never reports its life state
            m.Life = 0;
            m.Aggro = false;
            m.ActionGeneration++;
            Game.ForgetMonsterAction(area, m);
            ClearMonsterAuraCarrier(area, m);
            area.Monsters.Remove(id);
            world.MonsterOrigins.TryRemove(id, out _);
            (removed ??= []).Add(id);
        }
        return removed;
    }

    // The boss frame checks its life floor on life updates. During a form swap the incoming
    // actor can inherit a higher floor than its own next phase. The overlay stays latched
    // until the hidden flag clears, even when combat resumes without a life change.
    public static void PublishBossBarProtection(GameArea area, uint id, SpawnedMonster boss, bool immune)
    {
        int floor = immune && boss.MaxLife > 0 ? (int)Math.Ceiling(100.0 * boss.Life / boss.MaxLife)
            : boss.LifePhases?.NextPercent ?? 0;
        area.Stats.Set(id, Stat.CannotDropBelowPctLife, floor);
        area.Stats.Set(id, Stat.VirtualIsHiddenMonster, immune ? 1 : 0);
    }

    public static void ClearBossBarProtection(GameArea area, uint id)
    {
        area.Stats.Set(id, Stat.CannotDropBelowPctLife, 0);
        area.Stats.Set(id, Stat.VirtualIsHiddenMonster, 0);
    }

    public static void SetInvulnerable(Player runner, uint id, SpawnedMonster m, bool invulnerable, ushort? buffRow = null)
    {
        m.DamageImmune = invulnerable;
        if (invulnerable)
        {
            NotifyConduitTargetChanged(m, AreaTime(runner));
            m.SetTemporaryStats(InvulnerableStatKey, CannotBeDamagedStats);
            m.RebuildStats();
            if (buffRow is ushort b) runner.Area.Buffs.Set(id, new(b, id));
        }
        else
        {
            m.RemoveTemporaryStats(InvulnerableStatKey);
            m.RebuildStats();
            if (buffRow is ushort b) runner.Area.Buffs.Clear(id, b, id);
        }
        m.PresentationChanged?.Invoke();
    }

    public static void ClearInvulnerableOnUnload(GameArea area, uint id, SpawnedMonster m, ushort? buffRow = null)
    {
        m.DamageImmune = false;
        m.RemoveTemporaryStats(InvulnerableStatKey);
        m.RebuildStats();
        if (buffRow is ushort b) area.Buffs.Clear(id, b, id);
        m.PresentationChanged?.Invoke();
    }

    public static async Task<bool> SetMonsterTransition(Player runner, uint id, SpawnedMonster m, byte state, string? log = null)
    {
        if (m.Variety is null) return false;
        int idx = m.Variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        if (idx < 0) return false;
        var bytes = InstanceEntities.TransitionableUpdate(id, (byte)idx, state);
        // The runner may be in another instance by the time the send returns.
        var origins = runner.Instance.World.MonsterOrigins;
        if (!await SendWorldRecord(runner, id, () => bytes, log))
            return false;
        if (origins.TryGetValue(id, out var origin))
            origins[id] = origin with { Object = origin.Object with { TransitionState = state } };
        return true;
    }

    public static MonsterAttack PhysicalAttack(SpawnedMonster source, double scale, double radius = 14)
    {
        var (min, max) = Monsters.BaseDamage(source.Variety!, source.Level) ?? (8, 12);
        return new(0x4000, 1.0, radius, DamagePacket.Of(DamageType.Physical, min * scale, max * scale))
        { Spell = false, Scripted = true };
    }

    public static MonsterAttack ElementalSpellAttack(SpawnedMonster source, DamageType element, double scale, double radius = 16)
    {
        var (min, max) = Monsters.BaseDamage(source.Variety!, source.Level) ?? (8, 12);
        return new(0x4000, 1.0, radius, DamagePacket.Of(element, min * scale, max * scale))
        { Spell = true, Scripted = true };
    }

    public static void AdvancePhases(LifePhaseGate phases, int completedCount)
    {
        while (phases.Completed < completedCount)
        {
            if (!phases.Begin(0, 1)) break;
            phases.Finish();
        }
    }

    public static async Task<ArenaGate?> CreateGate(Player runner, string objectType, GlyphQuest.Placement at,
        bool startLocked, byte lockedState, byte unlockedState, string? fallbackModel = null)
    {
        if (QuestObjectTypes.Find(objectType) is not { } info || !QuestObject.CanSerialize(info.Components))
            return null;
        int trIdx = QuestObject.TransitionableIndex(info.Components);
        if (trIdx < 0) return null;
        bool hasBlockage = info.Components.Contains("TriggerableBlockage");
        int size = Math.Max(2, info.Size);
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model ?? fallbackModel : at.Model);
        uint id = runner.TakeObjectId();
        var gate = new ArenaGate(id, objectType, model, at.X, at.Y, at.Rotation, at.Z, trIdx, size, hasBlockage, lockedState, unlockedState)
        {
            Locked = startLocked,
            Components = info.Components,
            Flipped = at.Flipped,
            Scale = at.Scale > 0 && float.IsFinite(at.Scale) ? at.Scale : 1f,
        };
        var startInstance = runner.Instance;
        var startArea = runner.Area;
        if (!await SendWorldCreate(runner, id, () => GateCreate(gate),
            null, wake: true, awaitBirth: false))
            return null;
        // The instance's own record of the object, as the arena markers have (RegisterSceneMarkers).
        SaveGateSceneObject(startInstance, gate);
        if (ReferenceEquals(runner.Area, startArea))
            PresentedGates.GetValue(runner, _ => []).Add(id);
        foreach (var p in startInstance.InGamePlayers())
            if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent && ReferenceEquals(p.Area, startArea))
            {
                try { await PresentGateForPlayer(p, gate); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        return gate;
    }

    /// <summary>Rehydrates an existing gate handle from persisted instance state after hot-reload without allocating a
    /// new object id or emitting a duplicate <c>0x02bb</c> create.</summary>
    public static ArenaGate? RestoreGate(InstanceState instance, uint id, string objectType, GlyphQuest.Placement at,
        bool locked, byte lockedState, byte unlockedState, string? fallbackModel = null)
    {
        if (id == 0 || QuestObjectTypes.Find(objectType) is not { } info || !QuestObject.CanSerialize(info.Components))
            return null;
        int trIdx = QuestObject.TransitionableIndex(info.Components);
        if (trIdx < 0) return null;
        bool hasBlockage = info.Components.Contains("TriggerableBlockage");
        int size = Math.Max(2, info.Size);
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model ?? fallbackModel : at.Model);
        var gate = new ArenaGate(id, objectType, model, at.X, at.Y, at.Rotation, at.Z, trIdx, size, hasBlockage, lockedState, unlockedState)
        {
            Locked = locked,
            Components = info.Components,
            Flipped = at.Flipped,
            Scale = at.Scale > 0 && float.IsFinite(at.Scale) ? at.Scale : 1f,
        };
        SaveGateSceneObject(instance, gate);
        return gate;
    }

    /// <summary>Adopts an existing <see cref="InstanceWorld.SceneObjects"/> gate entry if present (preserving its
    /// object id and avoiding duplicate <c>0x02bb</c> creates across hot-reload), or creates a new gate otherwise.
    /// An adopted gate that is already unlocked is never relocked on reload unless <paramref name="relockAdopted"/> is
    /// set; when <paramref name="startLocked"/> is false, an adopted locked gate is unlocked.</summary>
    public static async Task<ArenaGate?> CreateOrAdoptGate(Player runner, string objectType, GlyphQuest.Placement at,
        bool startLocked, byte lockedState, byte unlockedState, string? fallbackModel = null, bool oneWay = false,
        bool relockAdopted = false)
    {
        var startInstance = runner.Instance;
        var startArea = runner.Area;
        string key = GateSceneKey(objectType, at.X, at.Y);
        if (startInstance.World.SceneObjects.TryGetValue(key, out var existing) && existing.Id != 0
            && string.Equals(existing.Type, objectType, StringComparison.Ordinal))
        {
            bool existingLocked = existing.Object.TransitionState == lockedState || existing.Object.Blocked;
            if (RestoreGate(startInstance, existing.Id, objectType, at, existingLocked,
                lockedState, unlockedState, fallbackModel) is { } restored)
            {
                bool shouldSync = !startLocked ? restored.Locked : (relockAdopted && !restored.Locked);
                if (shouldSync)
                    restored = oneWay
                        ? await SetOneWayGateLocked(runner, restored, startLocked)
                        : await SetGateLockedAndReturn(runner, restored, startLocked);
                foreach (var p in startInstance.InGamePlayers())
                    if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent && ReferenceEquals(p.Area, startArea))
                    {
                        try { await PresentGateForPlayer(p, restored); }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                    }
                return restored;
            }
        }
        return await CreateGate(runner, objectType, at, startLocked, lockedState, unlockedState, fallbackModel);
    }

    static async Task<ArenaGate> SetGateLockedAndReturn(Player runner, ArenaGate gate, bool locked)
    {
        await SetGateLocked(runner, gate, locked);
        return gate;
    }

    static string GateSceneKey(string type, int x, int y) => $"ArenaGate/{type}:{x},{y}";
    static string GateSceneKey(ArenaGate gate) => GateSceneKey(gate.Type, gate.X, gate.Y);

    static void SaveGateSceneObject(InstanceState instance, ArenaGate gate) =>
        instance.World.SceneObjects[GateSceneKey(gate)] = (gate.Id, gate.Type, new QuestObject(
            gate.X, gate.Y, gate.Components, gate.Rotation, gate.Z, gate.Model,
            TransitionState: gate.Locked ? gate.LockedState : gate.UnlockedState,
            Blocked: gate.HasBlockage && gate.Locked)
        {
            Flipped = gate.Flipped,
            Scale = gate.Scale,
        });

    /// <summary>The door's create as it stands now: its Transitionable state and its blockage as the gate is locked or not.</summary>
    static byte[] GateCreate(ArenaGate gate)
    {
        bool locked = gate.Locked;
        // Always pass blockage: true so Positioned uses dynamic + blocksNoWalker and never stamps a permanent static Hull.
        var blob = LabyrinthTrials.Blob(gate.Components, gate.Model ?? "", gate.X, gate.Y, gate.Rotation, gate.Scale,
            locked ? gate.LockedState
                : gate.UnlockedState, gate.Z, blockage: true, blocked: locked, states: null, flipped: gate.Flipped);
        return InstanceEntities.CreateObject(gate.Id, InstanceEntities.ObjectTypeHash(gate.Type), blob);
    }

    /// <summary>The gate's door for a player who has not been sent it, then its walk barrier: the create goes to the
    /// runner alone when the area has no frame yet, so a player who was there (or joins) without it is stopped by a
    /// barrier whose door they never received. Skipped while the area retains the create (AreaObjectRecords.Join writes
    /// it to a joiner) or this frame already carries one for them, so no client is ever sent a second 0x02bb.</summary>
    public static async Task PresentGateForPlayer(Player player, ArenaGate gate)
    {
        var startArea = player.Area;
        if (player.Closed || player.LeavingArea) return;
        var presented = PresentedGates.GetValue(player, _ => []);
        if (!presented.Contains(gate.Id) && !startArea.Objects.Has(gate.Id)
            && !startArea.Delta.HasCreateFor(gate.Id, player))
        {
            bool sent = false;
            await Private(player, async () =>
                sent = await SendWorldCreate(player, gate.Id, () => GateCreate(gate),
                    null, wake: true, awaitBirth: false));
            if (!sent || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, startArea))
                return;
            presented.Add(gate.Id);
        }
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, startArea))
            return;
        SyncGateForPlayer(player, gate);
    }

    public static async Task PresentGatesForPlayer(Player player, IEnumerable<ArenaGate> gates)
    {
        ArenaGate[] snapshot = [.. gates];
        for (int i = 0; i < snapshot.Length; i++)
            await PresentGateForPlayer(player, snapshot[i]);
    }

    public static Task SetGateLocked(Player runner, ArenaGate gate, bool locked) =>
        TrySetGateLocked(runner, gate, locked);

    /// <summary>Updates a gate's lock state and returns <c>true</c> only when every required world update was admitted
    /// by output; if output rejects, <see cref="ArenaGate.Locked"/> remains unchanged so callers can reconcile on the
    /// next tick.</summary>
    public static async Task<bool> TrySetGateLocked(Player runner, ArenaGate gate, bool locked)
    {
        if (gate.Locked == locked) return true;
        byte state = locked ? gate.LockedState : gate.UnlockedState;
        var transitionBytes = InstanceEntities.TransitionableUpdate(gate.Id, (byte)gate.TransitionableIndex, state);
        if (!await SendWorldRecord(runner, gate.Id, () => transitionBytes, null))
            return false;
        if (gate.HasBlockage)
        {
            var blockageBytes = InstanceEntities.BlockageUpdate(gate.Id, locked);
            if (!await SendWorldRecord(runner, gate.Id, () => blockageBytes, null))
                return false;
        }
        gate.Locked = locked;
        SaveGateSceneObject(runner.Instance, gate);
        foreach (var p in ActivePlayers(runner))
            SyncGateForPlayer(p, gate);
        return true;
    }

    /// <summary>Locks or unlocks a one-way door whose <c>.ot</c> defines <c>on_transition</c> (open) without
    /// <c>on_untransition</c> (close): unlocking uses <see cref="SetGateLocked"/>, while re-locking removes the open
    /// entity and recreates it in <c>LockedState</c> so <c>create_untransitioned</c> renders its closed state cleanly
    /// on every client.</summary>
    public static async Task<ArenaGate> SetOneWayGateLocked(Player runner, ArenaGate gate, bool locked)
    {
        if (gate.Locked == locked) return gate;
        if (!locked)
        {
            await SetGateLocked(runner, gate, false);
            return gate;
        }
        var startInstance = runner.Instance;
        var startArea = runner.Area;
        uint oldId = gate.Id;
        foreach (var p in startInstance.InGamePlayers())
        {
            if (p.Closed || p.LeavingArea || !ReferenceEquals(p.Area, startArea)) continue;
            if (SyncedGateStates.TryGetValue(p, out var map)) map.Remove(oldId);
            if (PresentedGates.TryGetValue(p, out var presented)) presented.Remove(oldId);
            ApplyGateBlocking(p, gate, locked: false);
        }
        int miIdx = gate.Components.ToList().IndexOf("MinimapIcon");
        if (miIdx >= 0)
            await SendWorldRecord(runner, oldId, InstanceEntities.HideMinimapIcon(oldId, (byte)miIdx), null);
        await SendWorldRemoval(runner, oldId, null);

        var viewer = LiveViewer(runner, startArea);
        if (viewer is null) return gate;
        uint nextId = viewer.TakeObjectId();
        var next = gate with { Id = nextId, Locked = true };
        if (!await SendWorldCreate(viewer, nextId, () => GateCreate(next), null, wake: true, awaitBirth: false))
            return gate;
        SaveGateSceneObject(startInstance, next);
        if (ReferenceEquals(viewer.Area, startArea))
            PresentedGates.GetValue(viewer, _ => []).Add(nextId);
        foreach (var p in startInstance.InGamePlayers())
            if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent && ReferenceEquals(p.Area, startArea))
            {
                try { await PresentGateForPlayer(p, next); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        return next;
    }

    internal static HashSet<(int X, int Y)> GateBarrierCells(Player player, ArenaGate gate)
    {
        if (!string.IsNullOrEmpty(gate.Model))
        {
            var hull = ServerLevels.ModelWalkCells(gate.Model, gate.X, gate.Y, gate.Rotation, scale: gate.Scale,
                mirrored: gate.Flipped);
            if (hull.Count > 0) return hull;
        }
        if (player.Layout.Walkable is { } walk)
        {
            var (halfX, halfY) = LabyrinthTrials.DoorHull(gate.Model ?? "");
            var cells = LabyrinthTrials.HullCells(gate.X, gate.Y, gate.Rotation, halfX * gate.Scale, halfY * gate.Scale)
                .Where(c => walk(c.X, c.Y)).ToHashSet();
            if (cells.Count > 0) return cells;
        }
        return [];
    }

    public static void SyncGateForPlayer(Player player, ArenaGate gate)
    {
        var map = SyncedGateStates.GetValue(player, _ => []);
        if (map.TryGetValue(gate.Id, out bool applied) && applied == gate.Locked)
            return;
        map[gate.Id] = gate.Locked;
        ApplyGateBlocking(player, gate, gate.Locked);
    }

    public static void SyncGatesForPlayer(Player player, IEnumerable<ArenaGate> gates)
    {
        foreach (var gate in gates)
            SyncGateForPlayer(player, gate);
    }

    public static void ReleaseGatesForPlayer(Player player, IEnumerable<ArenaGate> gates)
    {
        SyncedGateStates.TryGetValue(player, out var map);
        // The client loses the doors with the area: a later entry is presented them again.
        if (PresentedGates.TryGetValue(player, out var presented)) presented.Clear();
        foreach (var gate in gates)
        {
            map?.Remove(gate.Id);
            ApplyGateBlocking(player, gate, locked: false);
        }
    }

    public static void ReleaseGatesForArea(GameArea area, IEnumerable<ArenaGate> gates)
    {
        var gateList = gates as IReadOnlyCollection<ArenaGate> ?? [.. gates];
        if (gateList.Count == 0) return;
        foreach (var pair in SyncedGateStates)
        {
            if (ReferenceEquals(pair.Key.Area, area))
                ReleaseGatesForPlayer(pair.Key, gateList);
        }
    }

    public static IDisposable CleanupOnUnload() => new UnloadCleanup();

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose() => ReleaseAllGatesOnUnload();
    }

    public static void ReleaseAllGatesOnUnload()
    {
        foreach (var pair in SyncedGateStates)
        {
            var player = pair.Key;
            bool dirty = false;
            foreach (var gateId in pair.Value.Keys.ToArray())
            {
                player.RemoveBlocker(gateId);
                dirty |= player.RemoveDoorBarrier(gateId);
            }
            pair.Value.Clear();
            if (dirty) player.UpdateBarrier();
        }
        foreach (var pair in PresentedGates) pair.Value.Clear();
    }

    static void ApplyGateBlocking(Player player, ArenaGate gate, bool locked)
    {
        if (!locked || !gate.HasBlockage)
        {
            player.RemoveBlocker(gate.Id);
            if (player.RemoveDoorBarrier(gate.Id)) player.UpdateBarrier();
            return;
        }
        var barrier = GateBarrierCells(player, gate);
        if (barrier.Count > 0)
        {
            // CreateGate marks gates with blocksNoWalker = true, so client collision uses the TriggerableBlockage hull
            // cells alone rather than a Positioned square blocker.
            player.RemoveBlocker(gate.Id);
            player.SetDoorBarrier(gate.Id, barrier);
            player.UpdateBarrier();
        }
        else
        {
            player.SetBlocker(gate.Id, gate.X, gate.Y, gate.Size);
        }
    }
}
