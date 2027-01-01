using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// A monster's delayed strikes, for any monster skill whose area lands after its cast (MonsterAttack.Strike: Storm
/// Call's): the action's contact sets a marker at its aim with the skill's marker art, and when the marker's time is up
/// its area hit lands there with the owner's stats, the impact art drawn at the area's size. A strike that calls the
/// other markers down calls every marker of the same skill its owner has out. Markers leave with their owner.
/// </summary>
public static partial class Game
{
    // A volley keeps its action sequence across connections. Some effects
    // also limit the whole set of overlapping strikes to one hit per victim.
    readonly record struct PendingStrike(MonsterPlacedObjects.Marker Marker, ushort? Sequence, HashSet<uint>? HitOnce);

    sealed class AreaMarkers
    {
        public readonly Dictionary<uint, PendingStrike> Markers = [];
        public readonly Dictionary<uint, double> Impacts = [];
    }
    static readonly RuleTable<GameArea, AreaMarkers> MonsterMarkers = new();

    internal static bool IsMercenaryEarthquake(int effect) => effect is 5463 or 5464;

    internal static void RemoveMonsterMarkersOnUnload()
    {
        RemoveMercenaryConflagrationOnUnload();
        DefiledExtractorSawblade.RemoveOnUnload();
        RemoveMercenaryFlameWallsOnUnload();
        RemoveMercenaryImmolationOnUnload();
        RemoveMercenaryStaticStrikeOnUnload();
        RemoveMercenaryBladeVorticesOnUnload();
        RemoveMercenaryChainsOnUnload();
        RemoveMercenaryFrostShieldsOnUnload();
        RemoveMercenaryTrarthusOnUnload();
        RemoveMercenarySteelOnUnload();
        RemoveMercenaryRelicsOnUnload();
        MonsterSkills.RemoveHostileFlameLinksOnUnload();
        RemoveMercenaryOfferingsOnUnload();
        MonsterSkills.RemoveMercenaryAllyGuardsOnUnload();
        RemoveMercenarySkitterbotsOnUnload();
        RemoveMercenarySmokeMinesOnUnload();
        RemoveMercenaryMoltenShellsOnUnload();
        RemoveMercenaryWitheringStepsOnUnload();
        RemoveMercenaryAbsolutionOnUnload();
        RemoveMercenaryWarcriesOnUnload();
        RemoveEnemySigilsOnUnload();
        RemoveHostileVenomGyresOnUnload();
        foreach (var (area, placed) in MonsterMarkers)
        {
            void Remove(GameArea world)
            {
                foreach (uint id in placed.Impacts.Keys)
                    world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
                foreach (var (marker, _, _) in placed.Markers.Values)
                    if (marker.Strike.MarkerArt is not null)
                        world.Delta.RemoveSharedObject(marker.Id, InstanceProtocol.RemoveObject(marker.Id));
                placed.Impacts.Clear();
                placed.Markers.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }

    // A pod or flare belongs to its source in this area, including after the AI target leaves.
    static void RetireCastVisual(GameArea area, uint id, SpawnedMonster owner, StagedAttack visual, double seconds)
    {
        area.Timers.Every(area.Frame, 1, timer =>
        {
            if (owner.Life > 0 && !owner.Dead && !StagedAttack.HeldGeneral(owner)
                && ReferenceEquals(area.Monsters.GetValueOrDefault(id), owner)) return;
            timer.Cancel();
            visual.Dispose();
        }, AreaDelayFrames(seconds), _ => visual.Dispose(), source: CombatLifetime);
    }

    internal static async Task PlaceMonsterMarker(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        MonsterDelayedStrike strike, (int X, int Y) aim, int? action = null,
        ushort? sequence = null, HashSet<uint>? hitOnce = null, double readyAfter = 0)
    {
        if (a.Effect is not int effect) return;
        uint placed = 0;
        await SendWorldBatch(player, [], admission =>
        {
            var markers = MonsterMarkers.GetOrCreateValue(player.Area);
            if (action is int generation ? !MonsterActionCurrent(player, id, m, generation)
                : !MonsterPresent(player, id, m)) return null;
            double now = AreaTime(player);
            if (IsMercenaryEarthquake(effect) && markers.Markers.Values.Any(pending => pending.Marker.Owner == id
                && pending.Marker.Effect == effect && ReferenceEquals(pending.Marker.Monster, m) && pending.Marker.StrikeAt > now))
                return null;
            uint marker = player.TakeObjectId();
            var payload = a with { Strike = null, AlwaysBleedsOnHit = effect == MercenaryBladestorm || a.AlwaysBleedsOnHit };
            var bytes = new WorldRecordBuilder(player, admission);
            if (strike.PerOwnerLimit > 0)
                foreach (var oldest in markers.Markers.Values.Select(item => item.Marker).Where(other => other.Owner == id && other.Effect == effect)
                    .OrderByDescending(other => other.Id).Skip(strike.PerOwnerLimit - 1).ToArray())
                {
                    markers.Markers.Remove(oldest.Id);
                    if (oldest.Strike.MarkerArt is not null) bytes.Remove(oldest.Id);
                }
            if (strike.PulseSeconds > 0)
            {
                double areaScale = m.Effects.AreaScaleFactor;
                if (effect == MercenaryBladestorm)
                {
                    var stats = NativeMonsterSkillStats(SkillsFor(player), effect, m.Level);
                    int Get(uint key) => NativeMonsterStat(stats, key);
                    int Combined(uint key) => ActorScale.Saturate((long)Get(key) + m.Effects[key]);
                    double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
                        key => m.Effects[key], Get);
                    strike = strike with
                    {
                        Seconds = duration > 0 ? duration : strike.Seconds,
                        PulseSeconds = Math.Max(.05, a.Seconds),
                        PulseRadius = SkillArea.Radius(BladestormRadius, Combined, spell: false),
                        TargetRadius = strike.TargetRadius * areaScale,
                    };
                }
                else
                {
                    strike = strike with
                    {
                        PulseRadius = strike.PulseRadius * areaScale,
                        TargetRadius = strike.TargetRadius * areaScale,
                    };
                }
            }
            markers.Markers[marker] = new(new(marker, id, m, effect, payload, strike, aim, now + strike.Seconds)
            {
                ReadyAt = now + readyAfter,
                NextPulseAt = now + strike.PulseSeconds,
            }, sequence, hitOnce);
            placed = marker;
            if (strike.MarkerArt is not { } art) return bytes.Count > 0 ? bytes.Build() : null;
            float scale = effect == MercenaryBladestorm ? (float)(strike.PulseRadius / BladestormRadius) : 1;
            bytes.Create(marker, InstanceEntities.CreateObject(marker, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(aim.X, aim.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = scale, AnimatedFlags = strike.StationaryPulses ? (byte)8 : (byte)0 }.Blob()));
            bytes.Presentation(marker, InstanceProtocol.EnterWakeZone(marker));
            return bytes.Build();
        });
        if (placed != 0 && (ServerTrace.Combat || ServerTrace.Ai || strike.MarkerArt is not null))
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) sets marker 0x{placed:x} at ({aim.X}, {aim.Y}), "
                + $"strikes in {strike.Seconds:0.00}s, radius {a.AreaRadius:0.#}; art {strike.MarkerArt ?? "none"}");
    }

    /// <summary>Each tick: markers whose owner is gone leave, due markers (with the others they call down) strike, and
    /// impact art whose time is up leaves.</summary>
    static async Task MonsterMarkersTick(Player player)
    {
        await TickMercenaryConflagration(player);
        await DefiledExtractorSawblade.Tick(player);
        await TickMercenaryImmolation(player);
        await TickMercenaryStaticStrike(player);
        await TickMercenaryTrarthus(player);
        await TickMercenaryChains(player);
        var area = player.Area;
        if (!MonsterMarkers.TryGetValue(area, out var placed) || (placed.Markers.Count == 0 && placed.Impacts.Count == 0))
            return;
        List<PendingStrike> struck = [];
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            foreach (var (impact, until) in placed.Impacts.ToArray())
                if (now >= until)
                {
                    placed.Impacts.Remove(impact);
                    bytes.Remove(impact);
                }
            foreach (var pending in placed.Markers.Values.ToArray())
            {
                var marker = pending.Marker;
                if (!placed.Markers.ContainsKey(marker.Id)) continue;
                bool owner = MarkerOwnerPresent(area, marker);
                if (owner && now < marker.StrikeAt)
                {
                    double interval = marker.Strike.PulseSeconds;
                    if (interval > 0 && now >= marker.NextPulseAt)
                    {
                        marker.NextPulseAt += (1 + Math.Floor((now - marker.NextPulseAt) / interval)) * interval;
                        if ((marker.Strike.StationaryPulses ? marker.At : MonsterMarkerPulseTarget(player, marker, now)) is { } target)
                            Strike(pending with { Marker = marker with
                            {
                                At = target, Payload = marker.Payload with { AreaRadius = marker.Strike.PulseRadius },
                            } });
                    }
                    continue;
                }
                if (owner && marker.Strike.StrikesTogether)
                {
                    foreach (var other in placed.Markers.Values.Where(o =>
                        o.Marker.Owner == marker.Owner && o.Marker.Effect == marker.Effect).ToArray())
                        Remove(other, true);
                }
                else Remove(pending, owner);
            }
            return bytes.Count > 0 ? bytes.Build() : null;

            void Remove(PendingStrike pending, bool strike)
            {
                var gone = pending.Marker;
                placed.Markers.Remove(gone.Id);
                if (gone.Strike.MarkerArt is not null) bytes.Remove(gone.Id);
                if (strike && !gone.Strike.StationaryPulses) Strike(pending);
            }

            void Strike(PendingStrike pending)
            {
                struck.Add(pending);
                var going = pending.Marker;
                if (going.Effect == SanctuaryMap.Blast && going.Monster.Variety?.Row == SanctuaryMap.Lycia
                    && player.Layout.Id == SanctuaryMap.Area)
                    CascadeLyciaBlast(player, going, placed, bytes, now);
                if (going.Effect == MercenaryPhysicalBeaconEffect && going.Payload.Ground is { } ground)
                {
                    var patch = CreateMonsterConsecrationLocked(area, [player], going.At, now, ground.Radius, ground.Seconds);
                    MonsterConsecratedGrounds.GetOrCreateValue(area).Add(patch with
                    {
                        RegenPerMinute = ground.Stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct),
                    });
                }
                if (going.Strike.ImpactArt is not { } art) return;
                uint impact = player.TakeObjectId();
                placed.Impacts[impact] = now + going.Strike.ImpactSeconds;
                bytes.Create(impact, InstanceEntities.CreateObject(impact, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(going.At.X, going.At.Y, art)
                    { Flags0 = EffectObject.FixedRotation, Scale = AreaArtScale(going.Payload.AreaRadius, art) }.Blob()));
                bytes.Presentation(impact, InstanceProtocol.EnterWakeZone(impact));
            }
        });
        if (struck.Count == 0) return;
        if (ServerTrace.Combat || ServerTrace.Ai)
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster markers strike: "
                + string.Join(", ", struck.Select(s => $"0x{s.Marker.Id:x} of 0x{s.Marker.Owner:x}")));
        var peers = AreaPlayers(player).ToArray();
        foreach (var pending in struck)
        {
            var marker = pending.Marker;
            if (SparkPair(marker.Effect) is not null && pending.Sequence is ushort sequence)
            {
                if (ReferenceEquals(player.Area, area) && MarkerOwnerPresent(area, marker))
                    ArchitectProjectiles.Spark(player, marker.Owner, marker.Monster, marker.At,
                        sequence, marker.Effect);
                continue;
            }
            await Task.WhenAll(peers.Select(peer => StrikeMarker(peer, area, pending)));
                if (marker.Effect != MercenaryPhysicalBeaconEffect && ReferenceEquals(player.Area, area) && MarkerOwnerPresent(area, marker))
                await LeaveSkillGround(player, marker.Owner, marker.Payload, marker.At);
        }
    }

    // GTLycia2MultiDelayedBlast. Commit the four smaller strikes once in the centre marker's world batch,
    // before dispatching damage to individual viewers. The child has its own damage, radius and delay.
    static void CascadeLyciaBlast(Player player, MonsterPlacedObjects.Marker centre, AreaMarkers placed,
        WorldRecordBuilder bytes, double now)
    {
        var child = centre.Monster.Kit.FirstOrDefault(skill => skill.Effect == SanctuaryMap.SmallBlast);
        if (child?.Attack.Strike is not { } strike) return;
        const string art = "Metadata/Effects/Spells/monsters_effects/League_Sanctum/LyciaBoss/ao/"
            + "delayed_blast/delayed_blast.ao";
        var payload = MonsterFrenzyAttackDamage(centre.Monster, child.Attack) with { Strike = null };
        strike = strike with { MarkerArt = art };
        var spots = BossMoves.RingSpots(centre.At, [(centre.Payload.AreaRadius, 4)], player.Layout, player.Barrier);
        foreach (var at in spots)
        {
            uint id = player.TakeObjectId();
            var marker = new MonsterPlacedObjects.Marker(id, centre.Owner, centre.Monster, child.Effect,
                payload, strike, at, now + strike.Seconds);
            placed.Markers[id] = new(marker, null, null);
            var effect = new EffectObject(at.X, at.Y, art)
            {
                Flags0 = EffectObject.FixedRotation,
                Scale = AreaArtScale(payload.AreaRadius, art),
            };
            bytes.Create(id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()));
            bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
        }
    }

    static Task StrikeMarker(Player peer, GameArea area, PendingStrike pending)
    {
        var (marker, sequence, hitOnce) = pending;
        bool Owner() => !peer.Closed && !peer.LeavingArea && !peer.Immune && peer.PendingTransfer is null
            && ReferenceEquals(peer.Area, area) && MarkerOwnerPresent(area, marker)
            && (!(IsMercenaryEarthquake(marker.Effect) || marker.Effect == MercenaryPhysicalBeaconEffect) || marker.Monster.CanFight(peer));
        if (!Owner() || !peer.Connection.PlayerSent || peer.PlayerUpdatesState is not PlayerUpdatesState updates)
            return Task.CompletedTask;
        bool Current() => Owner() && (marker.Effect != MercenaryBladestorm || marker.Monster.CanFight(peer));
        return AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, marker.Owner, marker.Monster,
            marker.Payload with { Ground = null }, marker.At, marker.Payload.AreaRadius,
            sequence ?? peer.NextActionSequence(), Current, pathFrom: null, reaveFrom: null, hitOnce));
    }

    static bool MarkerOwnerPresent(GameArea area, MonsterPlacedObjects.Marker marker) =>
        ReferenceEquals(area.Monsters.GetValueOrDefault(marker.Owner), marker.Monster)
        && !marker.Monster.Dead && marker.Monster.Life > 0 && !StagedAttack.HeldGeneral(marker.Monster);
    static (int X, int Y)? MonsterMarkerPulseTarget(Player player, MonsterPlacedObjects.Marker marker, double now)
    {
        if (InGracePeriod(player)) return null;
        List<(int X, int Y)> targets = [];
        if (player.PlayerLife > 0) Consider(player.Walk.Position(now));
        var fighters = player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values);
        foreach (var fighter in fighters.DistinctBy(fighter => fighter.Id))
            if (fighter.Monster.Life > 0 && !fighter.Monster.Dead) Consider(fighter.Monster.Walk.Position(now));
        return targets.Count == 0 ? null : targets[AreaRng(player).Next(targets.Count)];

        void Consider((int X, int Y) at)
        {
            if (Dist(marker.At, at) <= marker.Strike.TargetRadius) targets.Add(at);
        }
    }

    internal const ushort ScaleOverTimeTaskId = 0xe6d1;

    internal static byte[] ScaleOverTimeData(float startScale, float endScale, float elapsedSeconds, float durationSeconds)
    {
        var data = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0, 4), startScale);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4, 4), endScale);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8, 4), elapsedSeconds);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(12, 4), MathF.Max(0.05f, durationSeconds));
        return data;
    }

    // ---- Area-owned monster action helpers ---------------------------------------------------------------------------
    // A hostile mercenary action belongs to the area and its monster, not to the connection that happened to
    // drive the AI pass that started it. These keep its delayed stages and hits alive for the remaining peers.

    internal static bool MonsterAreaAlive(GameArea area, uint id, SpawnedMonster monster) =>
        CurrentGameWork && !monster.Dead && monster.Life > 0 && !StagedAttack.HeldGeneral(monster)
        && ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster);

    internal static bool MonsterActionRunning(GameArea area, uint id, SpawnedMonster monster, int action)
    {
        if (!MonsterAreaAlive(area, id, monster) || monster.StageRunning || monster.ActionGeneration != action
            || !(monster.Hostile || KingInMists.IsFetish(monster.Variety))) return false;
        double now = area.Time;
        if (monster.SwingGeneration == action && monster.Attack is { InPlace: true } && !monster.Ailments.Idle
            && MonsterActionFactor(monster, now) == 0) return false;
        return now >= monster.FlinchUntil && !MonsterArcticArmourActive(monster, now)
            && MonsterSummonMayActForArea(area, monster, now);
    }

    static bool MonsterSummonMayActForArea(GameArea area, SpawnedMonster child, double now)
    {
        if (child.SummonerId is null || !MonsterSummonParents.TryGetValue(child, out var parent)
            || parent.ActivationRange is not double range) return true;
        return area.Monsters.TryGetValue(parent.Id, out var held) && ReferenceEquals(held, parent.Monster)
            && !held.Dead && held.Life > 0 && Dist(child.Walk.Position(now), held.Walk.Position(now)) <= range;
    }

    internal static Player? AreaViewer(Player preferred, InstanceState instance, GameArea area)
    {
        if (!preferred.Closed && !preferred.LeavingArea && ReferenceEquals(preferred.Instance, instance)
            && ReferenceEquals(preferred.Area, area)) return preferred;
        foreach (var peer in instance.PlayersSnapshot)
            if (!peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance)
                && ReferenceEquals(peer.Area, area)) return peer;
        return null;
    }

    internal static Player[] AreaPlayersIn(InstanceState instance, GameArea area)
    {
        List<Player> players = [];
        foreach (var peer in instance.PlayersSnapshot)
            if (!peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance)
                && ReferenceEquals(peer.Area, area)) players.Add(peer);
        return [.. players];
    }

    /// <summary>Waits on the area's clock (its frames, which pause and stop with the area), not on a connection.</summary>
    internal static Task AreaClockDelay(GameArea area, double seconds)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long frames = AreaDelayFrames(seconds);
        void Add(GameArea world)
        {
            world.Timers.Add(new AreaTimer
            {
                EndFrame = world.Frame + frames,
                OnEnd = _ => done.TrySetResult(),
                OnCancel = () => done.TrySetCanceled(),
                Source = CombatLifetime,
            }, world.Frame);
        }
        if (area.Driven)
        {
            if (area.Owned) Add(area); else area.Defer(Add);
            return done.Task;
        }
        return Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)));
    }

    /// <summary>Runs delayed work on the area's frames even when the initiating player has left; the work resolves the
    /// live viewer and monster itself. A module unload drops the timer with <see cref="CombatLifetime"/>.</summary>
    internal static void MonsterAreaAfter(Player? preferred, GameArea area, double seconds, Func<Task> work)
    {
        if (!area.Driven)
        {
            if (preferred is not null) StagedAttack.After(preferred, seconds, work);
            else _ = Delayed();
            return;
        }
        void Queue(GameArea world)
        {
            world.Timers.After(world.Frame, AreaDelayFrames(seconds), timer =>
            {
                if (!CurrentGameRules) return;
                _ = Run();
            }, source: CombatLifetime);
        }
        async Task Delayed()
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)));
            await Run();
        }
        async Task Run()
        {
            AreaUpdateContext.Value = null;
            Program.ActingPlayer.Value = null;
            Program.ProjectileOutputGuard.Value = null;
            try { await work(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[gateway] monster area work failed: {ServerLog.Describe(ex)}"); }
        }
        if (area.Owned) Queue(area); else area.Defer(Queue);
    }

    /// <summary>Creates a server-owned effect object for a monster's timed visual, tracked in
    /// <see cref="MonsterMarkers"/> so area teardown and hot reload remove it. The sender is resolved from the area so
    /// a guest still sees it after the initiating player leaves.</summary>
    internal static async Task<uint> SpawnMonsterEffectObject(Player preferred, InstanceState instance, GameArea area,
        (int X, int Y) at, string art, double seconds, float scale = 1f, float rotation = 0f)
    {
        if (AreaViewer(preferred, instance, area) is not { } sender) return 0;
        uint spawned = 0;
        await SendWorldBatch(sender, [], admission =>
        {
            if (!CurrentGameWork || sender.Closed || sender.LeavingArea || !ReferenceEquals(sender.Area, area)) return null;
            var markers = MonsterMarkers.GetOrCreateValue(area);
            uint id = sender.TakeObjectId();
            markers.Impacts[id] = AreaTime(sender) + Math.Max(.05, seconds);
            spawned = id;
            var bytes = new WorldRecordBuilder(sender, admission);
            bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, art)
                { Flags0 = EffectObject.FixedRotation, Rotation = rotation, Scale = scale }.Blob()));
            bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
            return bytes.Build();
        });
        return spawned;
    }

    /// <summary>Spawns a scaled server-owned area effect (e.g. a ChargedBlast telegraph ring) tracked in
    /// <see cref="MonsterMarkers"/> so area teardown, hot-reload, or fallback expiry always removes it. When
    /// <paramref name="endRadius"/> differs from <paramref name="startRadius"/> and <paramref name="scaleSeconds"/>
    /// is positive, attaches the native <c>ScaleOverTime</c> (0xe6d1, 3.29.3c <c>0x141fdff50</c>) task so the client
    /// smoothly interpolates Positioned scale in place without restarting the effect's animation or sound loop.</summary>
    internal static async Task<uint> SpawnMonsterAreaEffect(Player player, GameArea area, uint ownerId, SpawnedMonster owner,
        (int X, int Y) at, string art, double startRadius, double fallbackSeconds,
        double endRadius = 0, double scaleSeconds = 0)
    {
        uint spawned = 0;
        await SendWorldBatch(player, [], admission =>
        {
            var markers = MonsterMarkers.GetOrCreateValue(area);
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                || !MonsterPresent(player, ownerId, owner)) return null;
            double now = AreaTime(player);
            uint effectId = player.TakeObjectId();
            markers.Impacts[effectId] = now + Math.Max(0.5, fallbackSeconds);
            spawned = effectId;
            float startScale = AreaArtScale(startRadius, art);
            var bytes = new WorldRecordBuilder(player, admission);
            bytes.Create(effectId, InstanceEntities.CreateObject(effectId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, art)
                { Flags0 = EffectObject.FixedRotation, Scale = startScale }.Blob()));
            bytes.Presentation(effectId, InstanceProtocol.EnterWakeZone(effectId));
            if (endRadius > 0 && scaleSeconds > 0)
            {
                float endScale = AreaArtScale(endRadius, art);
                if (MathF.Abs(endScale - startScale) > 1e-4f)
                    bytes.Presentation(effectId, InstanceEntities.AddTask(effectId, ScaleOverTimeTaskId,
                        ScaleOverTimeData(startScale, endScale, 0f, (float)scaleSeconds)));
            }
            return bytes.Build();
        });
        return spawned;
    }

    /// <summary>Atomically removes a previously spawned monster area effect and optionally creates a scaled
    /// replacement/impact effect in the same world batch, returning the new effect's object ID (or 0 if none was
    /// created).</summary>
    internal static async Task<uint> FinishMonsterAreaEffect(Player player, GameArea area, uint removeId,
        (int X, int Y)? impactAt, string? impactArt, double impactRadius, double impactSeconds,
        uint endActionActorId = 0)
    {
        if (removeId == 0 && impactArt is null && endActionActorId == 0) return 0;
        bool sent = false;
        uint createdId = 0;
        var sender = !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area)
            ? player
            : player.Instance is { } inst && LiveAreaPlayer(player, inst) is { } live && ReferenceEquals(live.Area, area)
                ? live : null;
        if (sender is not null)
        {
            await SendWorldBatch(sender, [], admission =>
            {
                if (!CurrentGameWork || sender.Closed || sender.LeavingArea || !ReferenceEquals(sender.Area, area))
                    return null;
                var placed = MonsterMarkers.GetOrCreateValue(area);
                var bytes = new WorldRecordBuilder(sender, admission);
                if (removeId != 0 && placed.Impacts.Remove(removeId))
                    bytes.Remove(removeId);
                if (impactAt is { } at && impactArt is not null && impactSeconds > 0)
                {
                    uint impactId = sender.TakeObjectId();
                    placed.Impacts[impactId] = AreaTime(sender) + impactSeconds;
                    createdId = impactId;
                    bytes.Create(impactId, InstanceEntities.CreateObject(impactId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(at.X, at.Y, impactArt)
                        { Flags0 = EffectObject.FixedRotation, Scale = AreaArtScale(impactRadius, impactArt) }.Blob()));
                    bytes.Presentation(impactId, InstanceProtocol.EnterWakeZone(impactId));
                }
                if (endActionActorId != 0 && !sender.Connection.LockstepClient)
                    bytes.Presentation(endActionActorId, InstanceProtocol.ActionEnded(endActionActorId));
                sent = true;
                return bytes.Count > 0 ? bytes.Build() : null;
            });
        }
        // If no live connection sent the removal (e.g. player disconnected mid-cast while peers may remain), defer
        // expiry onto the area frame so AreaMarkers.Impacts is never mutated concurrently off-frame.
        if (!sent && removeId != 0)
        {
            void Expire(GameArea targetArea)
            {
                if (MonsterMarkers.TryGetValue(targetArea, out var leftover)
                    && leftover.Impacts.ContainsKey(removeId))
                    leftover.Impacts[removeId] = double.NegativeInfinity;
            }
            if (area.Driven && !area.Owned) area.Defer(Expire);
            else Expire(area);
        }
        return createdId;
    }
}
