using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// Grounds a monster's skill leaves where the player can stand in them (burning ground from a Fire Trap, Caustic Arrow's
/// caustic ground, Desecrate's, Toxic Rain's), for any monster and skill: a GroundEffectTypes kind (Fire, CausticCloud,
/// Desecration...) drawn as a <see cref="GroundEffectObject"/> with one of the kind's GroundEffects rows, and the kind's
/// buff (GroundEffectTypes BuffDefinition1: ground_fire_burn, caustic_cloud, ground_desecration) held on the player while
/// they stand in it, with the stats the skill gives the ground (its <c>base_{type}_damage_taken_per_minute</c>: the
/// skill's <c>base_{type}_damage_to_deal_per_minute</c>). The degeneration and the look are the player's debuffs'
/// (Game.PlayerDebuffs). Grounds of one kind do not add up: the player has the strongest of those they stand in.
/// A ground outlives its owner and goes when its time is up or the area changes.
/// </summary>
public static partial class Game
{
    /// <summary>A ground kind as drawn: the buff it keeps on whoever stands in it, its GroundEffects row and art, and the
    /// radius (world units) the art is drawn for (GroundEffects __col4, as FlaskGrounds reads it).</summary>
    public sealed record GroundKind(string Type, ushort BuffRow, ushort ArtRow, string Art, double ArtRadius,
        bool UseEffectObject = false)
    {
        /// <summary>The radius the art is drawn for, in cells.</summary>
        public double ArtCells => ArtRadius / WorldPerCell;
    }

    static MonsterPlacedObjects.Ground ToGroundRecord(GroundEffectComponent ge) =>
        new(ge.Owner.Id, ge.SourceEntityId, ge.AppliedBuffRow, ge.BuffStats ?? EmptyHostileGroundStats,
            ge.Owner.Positioned?.GridPosition ?? default, ge.Radius, ge.Until, ge.Drawn, ge.UsesEffectObject);

    static readonly IReadOnlyDictionary<uint, int> EmptyHostileGroundStats = new Dictionary<uint, int>();

    internal static IEnumerable<MonsterPlacedObjects.Ground> HostileGroundsIn(World area)
    {
        var list = area.ActiveGroundEffects;
        if (list.Count == 0) return [];
        var result = new List<MonsterPlacedObjects.Ground>();
        for (int i = 0; i < list.Count; i++)
        {
            var ge = list[i];
            if (ge.Hostile && ge.Owner is { IsAliveInWorld: true })
                result.Add(ToGroundRecord(ge));
        }
        return result;
    }

    static void RegisterNativeHostileGroundEntity(World area, uint id, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, float radius, float seconds, double until, bool drawn)
    {
        void Attach(World w)
        {
            var entity = new Entity(w, id, EntityFlags.IsGroundEffect, kind.Art);
            entity.AddComponent(new PositionedComponent(at.X, at.Y, (int)MathF.Ceiling(radius), SpatialGrid.RankNonBlocking));
            var ge = new GroundEffectComponent(owner, radius, seconds, kind.ArtRow, hostile: true,
                appliedBuffRow: kind.BuffRow, buffStats: stats, source: CombatLifetime)
            {
                Until = until,
                Drawn = drawn,
                UsesEffectObject = kind.UseEffectObject,
                OnRemoved = e =>
                {
                    if (!drawn || e.World is not { } world) return;
                    if (!kind.UseEffectObject)
                        world.Delta.Add(e.Id, InstanceEntities.GroundEffectUpdate(e.Id, 0, 0f));
                    world.Delta.RemoveSharedObject(e.Id, InstanceProtocol.RemoveObject(e.Id));
                },
            };
            entity.AddComponent(ge);
            entity.AddComponent(new DiesAfterTimeComponent(seconds, killLifeOnExpiry: false, destroyOnExpiry: true));
            w.EntityManager.AddEntity(entity, awake: true);
        }
        if (area.Owned || !area.Driven) Attach(area);
        else area.Defer(Attach);
    }

    internal static void RemoveHostileGroundsOnUnload()
    {
        foreach (var (area, burns) in WickerBurns)
            foreach (uint id in burns.Keys)
                area.Buffs.Clear(id, RighteousFireBuffRow, id);
        foreach (var (area, _) in AreaFrames.LiveAreas())
        {
            var list = area.ActiveGroundEffects;
            var ids = new List<uint>();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var ge = list[i];
                if (!ge.Hostile || !ReferenceEquals(ge.Source, CombatLifetime)) continue;
                if (ge.Drawn) ids.Add(ge.Owner.Id);
                ge.Owner.Destroy();
            }
            if (ids.Count > 0) ArenaHazards.RetireObjects(area, [.. ids]);
        }

        // A held ground has no expiry. Remove only the buff instances this module held,
        // preserving other sources of the same buff on the player.
        foreach (var (player, holders) in GroundHolders)
        {
            if (holders.Count == 0 && !player.OnBurningGround && !player.InCausticCloud
                && !HasGroundContact(player, GroundContactSource.MonsterSkill) && !IsPlayerInHostileSmoke(player)) continue;
            player.OnBurningGround = false;
            player.InCausticCloud = false;
            if (holders.ContainsKey(ShockedGroundBuff)) player.ElementalAilments.GroundShockPct = 0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            if (!DebuffsOf.TryGetValue(player, out var set) || !ReferenceEquals(set.Area, player.Layout)) continue;
            for (int i = set.Active.Count - 1; i >= 0; i--)
            {
                var debuff = set.Active[i];
                if (debuff.Holder is null || !ReferenceEquals(debuff.Holder, holders.GetValueOrDefault(debuff.Row))) continue;
                ClearPlayerDebuff(player, debuff);
                set.Active.RemoveAt(i);
            }
        }
    }

    static Dictionary<string, (ushort Buff, List<(ushort Row, int Variation, int Version, string Art, double ArtRadius)> Art)> GroundTypes = default!;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadHostileGroundsData()
    {
        var kinds = new Dictionary<string, (ushort, List<(ushort, int, int, string, double)>)>(StringComparer.Ordinal);
        var ids = ClientTables.TableOrEmpty("GroundEffectTypes").Select(r => (Id: r.Text("Id") ?? "", Buff: r.IntOrNull("BuffDefinition1") ?? 0)).ToList();
        foreach (var (id, buff) in ids) kinds.TryAdd(id, ((ushort)Math.Max(0, buff), []));
        foreach (var r in ClientTables.TableOrEmpty("GroundEffects"))
            if (r.IntOrNull("GroundEffectTypesKey") is int k && k >= 0 && k < ids.Count
                && r.Texts("AOFile").FirstOrDefault() is { Length: > 0 } art)
                kinds[ids[k].Id].Item2.Add(((ushort)r.Index, r.Int("__col1"), r.Int("__col2"), art, r.RealOrNull("__col4") ?? 0));
        GroundTypes = kinds;
    }

    /// <summary>A kind's look for a skin (its <c>ground_*_art_variation</c>; 0 the plain one): the kind's GroundEffects
    /// row of that variation in the current art (version 2) if it has one, else the older; the plain skin's when the
    /// variation has none. Null for a kind the tables do not have.</summary>
    public static GroundKind? GroundKindOf(string type, int variation = 0)
    {
        if (type == "ChaosSandstorm")
            return new(type, BuffRows.Find("sandstorm_chaos"), 0,
                "Metadata/Effects/Spells/monsters_effects/sandstorm/sandstorm_purple.ao", 0, UseEffectObject: true);
        if (type == DistantMemory.QuicksandKind && GroundKindOf("Quicksand", variation) is { } sand)
            return sand with { Type = type, BuffRow = DistantMemory.QuicksandBuff };

        if (!GroundTypes.TryGetValue(type, out var kind) || kind.Buff == 0) return null;
        var art = kind.Art.Where(a => a.Variation == variation).OrderByDescending(a => a.Version).FirstOrDefault();
        if (art.Art is null) art = kind.Art.Where(a => a.Variation == 0).OrderByDescending(a => a.Version).FirstOrDefault();
        if (art.Art is null) return null;
        // The gilded tar skin uses Liquid Gold rather than the generic tar debuff.
        ushort buff = type == "Tar" && art.Variation == 1 ? (ushort)805 : kind.Buff;
        return new(type, buff, art.Row, art.Art, art.ArtRadius);
    }

    /// <summary>Lays a ground of the kind at a cell for a time (seconds), reaching <paramref name="radius"/> cells,
    /// keeping its buff with <paramref name="stats"/> on the player standing in it. A kind without art (Art "") sends no
    /// object: the skill's own action draws that ground.</summary>
    public static async Task PlaceHostileGround(Player player, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double seconds,
        (int X, int Y)? trailEnd = null)
    {
        if (radius <= 0 || seconds <= 0) return;
        int count = 0;
        uint first = 0;
        var area = player.Area;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || !ReferenceEquals(player.Area, area)) return null;
            double now = AreaTime(player);
            if (player.Area.Monsters.TryGetValue(owner, out var source) && MonsterDamageSuppressed(source, now))
                stats = stats.Where(s => !GroundDamageStat(s.Key)).ToDictionary();
            bool drawn = kind.Art.Length > 0;
            float scale = kind.ArtRadius > 0 ? (float)(radius * WorldPerCell / kind.ArtRadius) : 1;
            var bytes = new WorldRecordBuilder(player, admission);
            var end = trailEnd ?? at;
            int segments = (int)Math.Ceiling(Dist(at, end) / Math.Max(1, radius));
            (int X, int Y)? previous = null;
            for (int i = 0; i <= segments; i++)
            {
                double fraction = segments > 0 ? (double)i / segments : 0;
                var point = (X: (int)Math.Round(at.X + (end.X - at.X) * fraction),
                    Y: (int)Math.Round(at.Y + (end.Y - at.Y) * fraction));
                if (point == previous) continue;
                previous = point;
                uint ground = player.TakeObjectId();
                if (count == 0) first = ground;
                RegisterNativeHostileGroundEntity(area, ground, owner, kind, stats, point, (float)radius, (float)seconds, now + seconds, drawn);
                count++;
                if (!drawn) continue;
                if (kind.UseEffectObject)
                    bytes.Create(ground, InstanceEntities.CreateObject(ground, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(point.X, point.Y, kind.Art) { Flags0 = EffectObject.FixedRotation }.Blob()));
                else
                    bytes.Create(ground, InstanceEntities.CreateObject(ground, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                        new GroundEffectObject(point.X, point.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 1 }.Blob()));
                bytes.Presentation(ground, InstanceProtocol.EnterWakeZone(ground));
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        if (count != 0)
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{owner:x} leaves {kind.Type} ground 0x{first:x} (GroundEffects row {kind.ArtRow}) at "
                + $"({at.X}, {at.Y}), radius {radius:0.#}, {seconds:0.#} s: " + string.Join(", ", stats.Select(s => $"{s.Key} {s.Value}"))
                + (count > 1 ? $" ({count} patches)" : ""));
    }

    /// <summary>Places a batch of shared area ground patches (such as map ground patches) in one frame/batch,
    /// broadcasting creates to all clients in the area and recording them in <c>area.Objects</c> for late-join
    /// and portal re-entry replay.</summary>
    internal static async Task<List<uint>> PlaceHostileGroundBatch(Player player,
        IReadOnlyList<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)> patches,
        double seconds)
    {
        if (patches.Count == 0 || seconds <= 0 || player.Closed || player.LeavingArea) return [];
        var area = player.Area;
        double placedAt = AreaTime(player);
        var entries = new List<(uint Id, byte[] CreateBytes)>(patches.Count);
        var ids = new List<uint>(patches.Count);
        for (int i = 0; i < patches.Count; i++)
        {
            var (kind, stats, at, radius) = patches[i];
            if (radius <= 0) continue;
            bool drawn = kind.Art.Length > 0;
            uint id = player.TakeObjectId();
            ids.Add(id);
            RegisterNativeHostileGroundEntity(area, id, 0, kind, stats, at, (float)radius, (float)seconds, placedAt + seconds, drawn);
            if (!drawn) continue;
            float scale = kind.ArtRadius > 0 ? (float)(radius * WorldPerCell / kind.ArtRadius) : 1;
            byte[] create = kind.UseEffectObject
                ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, kind.Art) { Flags0 = EffectObject.FixedRotation }.Blob())
                : InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                    new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 1 }.Blob());
            entries.Add((id, create));
        }
        if (entries.Count == 0) return ids;

        static void EmitDelta(World targetArea, List<(uint Id, byte[] CreateBytes)> created)
        {
            foreach (var (id, create) in created)
            {
                targetArea.Delta.Add(id, create, null, AreaDelta.Kind.Create);
                targetArea.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
            }
        }

        if (area.Owned)
            EmitDelta(area, entries);
        else if (area.Driven)
            area.Defer(a => EmitDelta(a, entries));
        else
        {
            var peers = AreaPlayers(player).Where(p => ReferenceEquals(p.Area, area) && !p.Closed && !p.LeavingArea).ToArray();
            if (peers.Length == 0) peers = [player];
            foreach (var peer in peers)
            {
                await SendWorldBatch(peer, [], admission =>
                {
                    if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) return null;
                    var bytes = new WorldRecordBuilder(peer, admission);
                    foreach (var (id, create) in entries)
                    {
                        bytes.Create(id, create);
                        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
                    }
                    return bytes.Count > 0 ? bytes.Build() : null;
                });
            }
        }
        return ids;
    }

    /// <summary>The owner's grounds in the player's area end now (a fight's lasting ground when the fight is over); the
    /// next tick takes them away.</summary>
    public static void ExpireHostileGrounds(Player player, uint owner)
    {
        var area = player.Area;
        double now = AreaTime(player);
        var list = area.ActiveGroundEffects;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var ge = list[i];
            if (ge.Hostile && ge.SourceEntityId == owner && ge.Until > now)
            {
                ge.Until = now;
                ge.TimeLeft = 0f;
                ge.Owner.Destroy();
            }
        }
    }

    /// <summary>World units per cell (the client's 10.869565 = 250 / 23).</summary>
    const double WorldPerCell = 250.0 / 23;

    // Per connection: the holder of each buff row the grounds keep on the player (one per row, the strongest ground's).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<ushort, object>> GroundHolders = new();
    static readonly RuleTable<InstanceState, ConcurrentDictionary<uint, MonsterPlacedObjects.Ground>> EncounterGrounds = new();

    internal static void PlaceEncounterGround(Player player, uint objectId, uint owner, GroundKind kind,
        IReadOnlyDictionary<uint, int> stats, (int X, int Y) at, double radius, double until) =>
        EncounterGrounds.GetOrCreateValue(player.Instance)[objectId] =
            new(objectId, owner, kind.BuffRow, stats, at, radius, until, false);

    internal static void ClearEncounterGrounds(Player player, uint owner)
    {
        if (!EncounterGrounds.TryGetValue(player.Instance, out var shared)) return;
        foreach (var (id, ground) in shared)
            if (ground.Owner == owner) shared.TryRemove(id, out _);
    }

    sealed class AreaMapGroundState
    {
        public readonly object RegenGate = new();
        public double LastConsecratedTick = double.NaN;
    }

    static AreaMapGroundState MapGroundStateFor(World area)
    {
        if (area.MapGroundStateSlot is AreaMapGroundState existing) return existing;
        var created = new AreaMapGroundState();
        area.MapGroundStateSlot = created;
        return created;
    }

    /// <summary>A map ground patch specification derived from area <see cref="MapMods"/>.</summary>
    public sealed record MapGroundPatchSpec(string Kind, IReadOnlyDictionary<uint, int> Stats);

    /// <summary>Extracts any map-wide ground patch modifiers (Burning, Desecrated, Chilled, Shocked, Consecrated Ground)
    /// from <paramref name="mods"/> using the live player-ground stat IDs.</summary>
    public static IReadOnlyList<MapGroundPatchSpec> MapGroundPatchSpecs(MapMods? mods)
    {
        if (mods is null) return [];
        var specs = new List<MapGroundPatchSpec>();

        long firePerMin = (long)mods.Get(Stat.MapBaseGroundFireDamageToDealPer10Seconds) * 6
            + mods.Get(Stat.MapBaseGroundFireDamageToDealPerMinute);
        if (firePerMin > 0)
            specs.Add(new("Fire", new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageTakenPerMinute] = ActorScale.Saturate(firePerMin),
            }));

        int desecratePerMin = mods.Get(Stat.MapBaseGroundDesecrationDamageToDealPerMinute);
        if (desecratePerMin > 0)
            specs.Add(new("Desecration", new Dictionary<uint, int>
            {
                [Stat.BaseChaosDamageTakenPerMinute] = desecratePerMin,
            }));

        int chillMag = mods.Get(Stat.MapGroundIceBaseMagnitude);
        if (chillMag <= 0 && mods.Get(Stat.MapGroundIce) > 0) chillMag = 10;
        if (chillMag > 0)
            specs.Add(new("Ice", new Dictionary<uint, int>
            {
                [Stat.ActionSpeedMinusPctFromChill] = Math.Min(30, chillMag),
            }));

        int shockMag = mods.Get(Stat.MapGroundLightningBaseMagnitude);
        if (shockMag <= 0 && mods.Get(Stat.MapGroundLightning) > 0) shockMag = 15;
        if (shockMag > 0)
            specs.Add(new("Lightning", new Dictionary<uint, int>
            {
                [Stat.BaseDamageTakenPlusPctFromShock] = shockMag,
            }));

        int consecratedRegen = mods.Get(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct);
        if (consecratedRegen <= 0 && mods.Get(Stat.MapGroundConsecrated) > 0) consecratedRegen = 300;
        if (consecratedRegen > 0)
            specs.Add(new("Consecration", new Dictionary<uint, int>
            {
                [Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct] = consecratedRegen,
            }));

        return specs;
    }

    internal static void StepConsecratedGroundRegen(World area, IReadOnlyList<MonsterPlacedObjects.Ground> consecrated,
        double now, Action<uint, uint> onLifeChanged)
    {
        if (consecrated.Count == 0) return;
        double dt = 0;
        var areaState = MapGroundStateFor(area);
        lock (areaState.RegenGate)
        {
            if (double.IsNaN(areaState.LastConsecratedTick))
                areaState.LastConsecratedTick = now;
            else if (now > areaState.LastConsecratedTick)
            {
                dt = Math.Min(now - areaState.LastConsecratedTick, 1.0);
                areaState.LastConsecratedTick = now;
            }
        }
        if (dt <= 0) return;
        double from = now - dt;
        foreach (var (id, m) in area.Monsters)
        {
            if (!m.Hostile || m.Dead || m.EntranceGrace || m.OnNonLethalZero is not null
                || m.Life == 0 || m.Life >= m.MaxLife
                || m.Effects[Stat.CannotRecoverLife] != 0
                || PanelStats.ZealotsOath(key => m.Effects[key])) continue;
            var pos = m.Walk.Position(now);
            int bestRate = 0;
            foreach (var cg in consecrated)
                if (Dist(pos, cg.At) <= cg.Radius)
                    bestRate = Math.Max(bestRate, cg.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct));
            if (bestRate <= 0) continue;
            double regenFactor = Math.Max(0, 1 + m.Effects[Stat.LifeRecoveryRatePlusPct] / 100.0);
            if (regenFactor <= 0) continue;
            double elapsed = ConsecratedGroundEffectiveSeconds(m, from, now);
            if (elapsed <= 0) continue;
            double recovery = (double)m.MaxLife * bestRate / 6000.0 * regenFactor * elapsed;
            double total = m.Regen + recovery;
            uint whole = (uint)Math.Min(uint.MaxValue, Math.Truncate(total));
            m.Regen = total - whole;
            if (whole == 0) continue;
            uint after = (uint)Math.Min(m.MaxLife, (long)m.Life + whole);
            if (after >= m.MaxLife) m.Regen = 0;
            if (after != m.Life)
            {
                m.Life = after;
                onLifeChanged(id, after);
            }
        }
    }

    // Read-only integration of monster regeneration-suppression windows over [from, now]; MonsterRegeneration owns pruning.
    static double ConsecratedGroundEffectiveSeconds(SpawnedMonster m, double from, double now)
    {
        if (now <= from) return 0;
        FrostBombDebuffs.TryGetValue(m, out var frostBomb);
        if (frostBomb is not null && frostBomb.Until <= from) frostBomb = null;
        double blightReduction = 1 - BlightRegenerationFactor(m, from, now);
        HinderRegeneration.TryGetValue(m, out var hinder);
        EnemyRegenWindows.TryGetValue(m, out var windows);
        double AfterOwnedHits(double first, double last) => EnemyRegenWindowTime(windows, first, last,
            static (a, b) => Math.Max(0, b - a));
        double AfterHinder(double first, double last) => hinder?.ReducedTime(first, last, AfterOwnedHits)
            ?? AfterOwnedHits(first, last);
        double RecoveryBetween(double first, double last)
        {
            if (last <= first) return 0;
            double baseElapsed = AfterHinder(first, last);
            double elapsed = baseElapsed;
            if (frostBomb is not null && elapsed > 0)
                elapsed -= AfterHinder(Math.Max(first, frostBomb.Started), Math.Min(last, frostBomb.Until))
                    * Math.Clamp(-frostBomb.Regeneration / 100d, 0, 1);
            if (blightReduction > 0 && elapsed > 0)
                elapsed -= baseElapsed * blightReduction;
            return Math.Max(0, elapsed);
        }
        double AfterEnervation(double first, double last) =>
            Enervations.TryGetValue(m, out var enervation) && enervation.Started < last && enervation.Until > first
                ? RecoveryBetween(first, enervation.Started) + RecoveryBetween(enervation.Until, last)
                : RecoveryBetween(first, last);
        double AfterPoison(double first, double last) => m.Poisons.LifeRegenerationTime(first, last, AfterEnervation);
        int rate = m.Effects[Stat.LifeRegenerationRatePlusPct];
        return m.ExistingCurses?.LifeRegenerationTime(from, now, rate, AfterPoison)
            ?? AfterPoison(from, now) * Math.Max(0, 1 + rate / 100d);
    }

    /// <summary>Each AI step: the grounds whose time is up (or of another area) go, and the player standing in grounds
    /// holds each kind's buff with the strongest one's stats.</summary>
    static async Task HostileGroundsTick(Player player)
    {
        var area = player.Area;
        var activeGrounds = area.ActiveGroundEffects;
        bool hasNativeHostile = false;
        for (int i = 0; i < activeGrounds.Count; i++)
            if (activeGrounds[i].Hostile) { hasNativeHostile = true; break; }
        var holders = GroundHolders.GetValue(player, _ => []);
        WickerBurns.TryGetValue(area, out var wickerBurns);
        EncounterGrounds.TryGetValue(player.Instance, out var shared);
        if (!hasNativeHostile && shared is not { IsEmpty: false } && holders.Count == 0 && !player.InCausticCloud
            && wickerBurns is not { IsEmpty: false } && !IsPlayerInHostileSmoke(player) && !HasGroundContact(player, GroundContactSource.MonsterSkill)) return;
        Dictionary<ushort, MonsterPlacedObjects.Ground?> standing = [];
        List<(uint Id, uint Life)>? peerLifeUpdates = null;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            // Retire any expired or ownerless Quicksand native GroundEffect entities immediately.
            for (int i = activeGrounds.Count - 1; i >= 0; i--)
            {
                var ge = activeGrounds[i];
                if (!ge.Hostile) continue;
                if (now < ge.Until && (ge.AppliedBuffRow != DistantMemory.QuicksandBuff
                    || area.Monsters.GetValueOrDefault(ge.SourceEntityId) is { Dead: false, Life: > 0 })) continue;
                ge.Owner.Destroy();
            }
            var playerAt = player.Walk.Position(now);
            bool exposed = player.PlayerLife > 0 && !player.Immune && player.PendingTransfer is null && !InGracePeriod(player);
            var unaffected = exposed && (hasNativeHostile || shared is { IsEmpty: false }) ? UnaffectedByGround(player) : default;
            ushort fireRow = GroundTypes.GetValueOrDefault("Fire").Buff;
            ushort causticRow = GroundTypes.GetValueOrDefault("CausticCloud").Buff;
            ushort fireBuff = unaffected.Burning ? fireRow : (ushort)0;
            ushort iceRow = GroundTypes.GetValueOrDefault("Ice").Buff;
            ushort lightningRow = GroundTypes.GetValueOrDefault("Lightning").Buff;
            ushort consecrationRow = GroundTypes.GetValueOrDefault("Consecration").Buff;
            ushort iceBuff = unaffected.Chilled || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Chill)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Chill, now) ? iceRow : (ushort)0;
            ushort lightningBuff = unaffected.Shocked || player.ElementalAilments.IsImmune(PlayerElementalAilments.Kind.Shock)
                || player.ElementalAilments.IsProtected(PlayerElementalAilments.Kind.Shock, now) ? lightningRow : (ushort)0;
            ushort desecrationRow = GroundTypes.GetValueOrDefault("Desecration").Buff;
            ushort desecrationBuff = exposed && DynamicScalingStats.UnaffectedByDesecratedGround(player) ? desecrationRow : (ushort)0;
            ushort smokeRow = GroundTypes.GetValueOrDefault("Smoke").Buff;
            var contact = GroundContact.None;
            bool inCaustic = false;
            bool inSmoke = false;
            List<MonsterPlacedObjects.Ground>? consecrated = null;
            foreach (ushort row in holders.Keys) standing[row] = null;
            if (shared is not null)
                foreach (var (id, ground) in shared)
                    if (now >= ground.Until) shared.TryRemove(id, out _);
            void SampleGround(MonsterPlacedObjects.Ground ground)
            {
                if (now >= ground.Until) return;
                if (consecrationRow != 0 && ground.BuffRow == consecrationRow
                    && ground.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct) > 0)
                {
                    (consecrated ??= []).Add(ground);
                    return;
                }
                if (!exposed || Dist(playerAt, ground.At) > ground.Radius) return;
                if (fireRow != 0 && ground.BuffRow == fireRow) contact |= GroundContact.Burning;
                if (iceRow != 0 && ground.BuffRow == iceRow) contact |= GroundContact.Chilled;
                if (lightningRow != 0 && ground.BuffRow == lightningRow) contact |= GroundContact.Shocked;
                if (causticRow != 0 && ground.BuffRow == causticRow) inCaustic = true;
                if (smokeRow != 0 && ground.BuffRow == smokeRow) { inSmoke = true; return; }
                if (fireBuff != 0 && ground.BuffRow == fireBuff
                    || iceBuff != 0 && ground.BuffRow == iceBuff
                    || lightningBuff != 0 && ground.BuffRow == lightningBuff
                    || desecrationBuff != 0 && ground.BuffRow == desecrationBuff) return;
                if (standing.GetValueOrDefault(ground.BuffRow) is { } best)
                {
                    long strength = Strength(ground), strongest = Strength(best);
                    if (strength < strongest || strength == strongest && ground.Id > best.Id) return;
                }
                standing[ground.BuffRow] = ground;
            }
            // O(1) 23x23 tile spatial query for player-touching hostile GroundEffectComponents!
            if (hasNativeHostile)
            {
                var tileSample = (Now: now, Sample: (Action<MonsterPlacedObjects.Ground>)SampleGround);
                area.ForEachGroundAt(playerAt, ref tileSample, static (in SpatialGrid.SpatialEntry e, ref (double Now, Action<MonsterPlacedObjects.Ground> Sample) ctx) =>
                {
                    if (e.Entity is GroundEffectComponent ge && ge.Hostile && ge.Owner is { IsAliveInWorld: true } && ctx.Now < ge.Until)
                        ctx.Sample(ToGroundRecord(ge));
                    return true;
                });
                // Consecrated map ground patches can heal monsters outside the player's own 23x23 tile.
                if (consecrationRow != 0)
                {
                    for (int i = 0; i < activeGrounds.Count; i++)
                    {
                        var ge = activeGrounds[i];
                        if (!ge.Hostile || ge.AppliedBuffRow != consecrationRow || now >= ge.Until || ge.Owner is not { IsAliveInWorld: true }) continue;
                        if (ge.BuffStats is not null && ge.BuffStats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct) > 0)
                            (consecrated ??= []).Add(ToGroundRecord(ge));
                    }
                }
            }
            if (shared is not null)
                foreach (var kv in shared) SampleGround(kv.Value);
            if (consecrated is not null)
                StepConsecratedGroundRegen(area, consecrated, now, (id, life) =>
                {
                    if (area.Owned)
                        area.Delta.Add(id, InstanceProtocol.LifeUpdate(id, life));
                    else
                    {
                        bytes.World(id, InstanceProtocol.LifeUpdate(id, life));
                        (peerLifeUpdates ??= []).Add((id, life));
                    }
                });
            SampleWickerRighteousFire(area, wickerBurns, playerAt, now, exposed, standing);
            bool onBurning = (contact & GroundContact.Burning) != 0;
            bool burningChanged = player.OnBurningGround != onBurning;
            player.OnBurningGround = onBurning;
            SetGroundContact(player, GroundContactSource.MonsterSkill, contact);
            player.InCausticCloud = inCaustic;
            SetPlayerInHostileSmoke(player, inSmoke);
            if (burningChanged && PlayerStat(player, Stat.MovementSpeedPlusPctWhileOnBurningGround) != 0)
            {
                MarkPlayerStats(player, PlayerStatStep.Sources);
                RecomputePoolsAndSpeed(player);
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        if (peerLifeUpdates is not null)
        {
            foreach (var peer in AreaPlayers(player))
            {
                if (ReferenceEquals(peer, player) || !ReferenceEquals(peer.Area, area) || peer.Closed || peer.LeavingArea) continue;
                await SendWorldBatch(peer, [], admission =>
                {
                    if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) return null;
                    var peerBytes = new WorldRecordBuilder(peer, admission);
                    foreach (var (id, life) in peerLifeUpdates)
                        peerBytes.World(id, InstanceProtocol.LifeUpdate(id, life));
                    return peerBytes.Count > 0 ? peerBytes.Build() : null;
                });
            }
        }
        foreach (var (row, ground) in standing)
        {
            if (!CurrentGameWork || !ReferenceEquals(player.Area, area) || player.LeavingArea || player.Closed) break;
            var holder = holders.TryGetValue(row, out var h) ? h : holders[row] = new object();
            if (ground is null) { await ReleasePlayerDebuff(player, holder); holders.Remove(row); }
            else await HoldPlayerDebuff(player, holder, row, ground.Owner, ground.Stats);
            if (row == ShockedGroundBuff)
                player.ElementalAilments.GroundShockPct = ground is not null && HasPlayerDebuff(player, row)
                    ? (int)Math.Truncate(ground.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPctFromShock)
                        * DamageFactor(PlayerStat(player, Stat.ShockedGroundEffectOnSelfPlusPct))) : 0;
        }
    }

    // A ground's strength: its damage a minute of every type, chill magnitude, or shock magnitude.
    static long Strength(MonsterPlacedObjects.Ground ground)
    {
        long sum = 0;
        foreach (var (key, value) in ground.Stats)
            if (key is Stat.ActionSpeedMinusPctFromChill or Stat.BaseDamageTakenPlusPctFromShock || GroundDamageStat(key))
                sum += value;
        return sum;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, bool> GroundDamageStatCache = [];
    static bool GroundDamageStat(uint stat) =>
        GroundDamageStatCache.GetOrAdd(stat, static key => Stats.Name(key).EndsWith("_damage_taken_per_minute", StringComparison.Ordinal));
}
