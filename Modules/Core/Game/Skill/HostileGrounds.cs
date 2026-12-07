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

    static readonly RuleTable<GameArea, ConcurrentDictionary<uint, MonsterPlacedObjects.Ground>> HostileGrounds = new();

    internal static IEnumerable<MonsterPlacedObjects.Ground> HostileGroundsIn(GameArea area) =>
        HostileGrounds.TryGetValue(area, out var grounds) ? grounds.Values : [];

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
        await SendWorldBatch(player, [], admission =>
        {
            if (player.Closed || player.LeavingArea) return null;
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
                HostileGrounds.GetOrCreateValue(player.Area)[ground] = new(ground, owner, kind.BuffRow, stats, point,
                    radius, now + seconds, drawn, kind.UseEffectObject);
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

    /// <summary>The owner's grounds in the player's area end now (a fight's lasting ground when the fight is over); the
    /// next tick takes them away.</summary>
    public static void ExpireHostileGrounds(Player player, uint owner)
    {
        if (!HostileGrounds.TryGetValue(player.Area, out var grounds)) return;
        double now = AreaTime(player);
        foreach (var (id, ground) in grounds)
            if (ground.Owner == owner && ground.Until > now) grounds[id] = ground with { Until = now };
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

    // Per player: the AreaLayout for which map ground patches have already been placed (so they spawn once per map).
    static readonly RuleTable<Player, AreaLayout> MapGroundsPlacedFor = new();
    static readonly RuleTable<Player, double[]> MapConsecratedTickAt = new();

    /// <summary>A map ground patch specification derived from area <see cref="MapMods"/>.</summary>
    public sealed record MapGroundPatchSpec(string Kind, IReadOnlyDictionary<uint, int> Stats, double Radius, int PatchCount);

    /// <summary>Extracts any map-wide ground patch modifiers (Burning, Desecrated, Chilled, Shocked, Consecrated Ground)
    /// from <paramref name="mods"/>.</summary>
    public static IReadOnlyList<MapGroundPatchSpec> MapGroundPatchSpecs(MapMods? mods)
    {
        if (mods is null) return [];
        int radiusRaw = mods.Get(Stat.MapGroundEffectRadius);
        double radius = radiusRaw > 0 ? Math.Clamp(radiusRaw, 6, 30) : 14.0;
        int density = mods.Get(Stat.MapGroundEffectPatchesPer100Tiles);
        int patchCount = density > 0 ? Math.Clamp(density / 2, 8, 24) : 12;
        var specs = new List<MapGroundPatchSpec>();

        long firePerMin = (long)mods.Get(Stat.MapBaseGroundFireDamageToDealPer10Seconds) * 6
            + mods.Get(Stat.MapBaseGroundFireDamageToDealPerMinute);
        if (firePerMin > 0)
            specs.Add(new("Fire", new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageTakenPerMinute] = ActorScale.Saturate(firePerMin),
            }, radius, patchCount));

        int desecratePerMin = mods.Get(Stat.MapBaseGroundDesecrationDamageToDealPerMinute);
        if (desecratePerMin > 0)
            specs.Add(new("Desecration", new Dictionary<uint, int>
            {
                [Stat.BaseChaosDamageTakenPerMinute] = desecratePerMin,
            }, radius, patchCount));

        int chillMag = mods.Get(Stat.MapGroundIceBaseMagnitude);
        if (chillMag <= 0 && mods.Get(Stat.MapGroundIce) > 0) chillMag = 10;
        if (chillMag > 0)
            specs.Add(new("Ice", new Dictionary<uint, int>
            {
                [Stat.MapGroundIceBaseMagnitude] = chillMag,
            }, radius, patchCount));

        int shockMag = mods.Get(Stat.MapGroundLightningBaseMagnitude);
        if (shockMag <= 0 && mods.Get(Stat.MapGroundLightning) > 0) shockMag = 15;
        if (shockMag > 0)
            specs.Add(new("Lightning", new Dictionary<uint, int>
            {
                [Stat.MapGroundLightningBaseMagnitude] = shockMag,
            }, radius, patchCount));

        int consecratedRegen = mods.Get(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct);
        if (consecratedRegen <= 0 && mods.Get(Stat.MapGroundConsecrated) > 0) consecratedRegen = 300;
        if (consecratedRegen > 0)
            specs.Add(new("Consecration", new Dictionary<uint, int>
            {
                [Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct] = consecratedRegen,
            }, radius, patchCount));

        return specs;
    }

    static async Task EnsureMapGroundPatches(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Layout.Walkable is not { } walkable) return;
        if (MapGroundsPlacedFor.TryGetValue(player, out var placedLayout) && ReferenceEquals(placedLayout, player.Layout)) return;
        MapGroundsPlacedFor.AddOrUpdate(player, player.Layout);

        var specs = MapGroundPatchSpecs(MapModsOf(player));
        if (specs.Count == 0) return;

        int w = Math.Max(1, player.Layout.GridW), h = Math.Max(1, player.Layout.GridH);
        var spawn = (player.Layout.SpawnX, player.Layout.SpawnY);
        var rng = new Random(HashCode.Combine(player.Seed, player.Layout.Hash, 0x4D415047));
        const double MapGroundDurationSeconds = 86400.0;

        foreach (var spec in specs)
        {
            if (GroundKindOf(spec.Kind) is not { } kind) continue;
            int placed = 0;
            for (int attempt = 0; attempt < spec.PatchCount * 12 && placed < spec.PatchCount; attempt++)
            {
                int x = rng.Next(w), y = rng.Next(h);
                if (!walkable(x, y)) continue;
                if (Dist((x, y), spawn) < spec.Radius + 12) continue;
                await PlaceHostileGround(player, 0, kind, spec.Stats, (x, y), spec.Radius, MapGroundDurationSeconds);
                placed++;
            }
        }
    }

    /// <summary>Each AI step: the grounds whose time is up (or of another area) go, and the player standing in grounds
    /// holds each kind's buff with the strongest one's stats.</summary>
    static async Task HostileGroundsTick(Player player)
    {
        await EnsureMapGroundPatches(player);
        var area = player.Area;
        HostileGrounds.TryGetValue(area, out var grounds);
        var holders = GroundHolders.GetValue(player, _ => []);
        EncounterGrounds.TryGetValue(player.Instance, out var shared);
        if ((grounds is null || grounds.IsEmpty) && shared is not { IsEmpty: false } && holders.Count == 0 && !player.InCausticCloud
            && !HasGroundContact(player, GroundContactSource.MonsterSkill)) return;
        Dictionary<ushort, MonsterPlacedObjects.Ground?> standing = [];
        int groundChill = 0, groundShock = 0;
        double tickAt = 0;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            tickAt = now;
            var bytes = new WorldRecordBuilder(player, admission);
            if (grounds is not null)
                foreach (var (id, ground) in grounds)
                {
                    if (now < ground.Until || !grounds.TryRemove(id, out _) || !ground.Drawn) continue;
                    if (!ground.UsesEffectObject) bytes.World(id, InstanceEntities.GroundEffectUpdate(id, 0, 0f));
                    bytes.Remove(id);
                }
            var playerAt = player.Walk.Position(now);
            bool exposed = player.PlayerLife > 0 && !InGracePeriod(player);
            var unaffected = exposed && (grounds is { IsEmpty: false } || shared is { IsEmpty: false }) ? UnaffectedByGround(player) : default;
            ushort fireRow = GroundTypes.GetValueOrDefault("Fire").Buff;
            ushort causticRow = GroundTypes.GetValueOrDefault("CausticCloud").Buff;
            ushort iceRow = GroundTypes.GetValueOrDefault("Ice").Buff;
            ushort lightningRow = GroundTypes.GetValueOrDefault("Lightning").Buff;
            ushort desecrationRow = GroundTypes.GetValueOrDefault("Desecration").Buff;
            ushort consecrationRow = GroundTypes.GetValueOrDefault("Consecration").Buff;
            ushort fireBuff = unaffected.Burning ? fireRow : (ushort)0;
            ushort iceBuff = unaffected.Chilled ? iceRow : (ushort)0;
            ushort lightningBuff = unaffected.Shocked ? lightningRow : (ushort)0;
            ushort desecrationBuff = (unaffected.Desecrated || (exposed && DynamicScalingStats.UnaffectedByDesecratedGround(player)))
                ? desecrationRow : (ushort)0;
            var contact = GroundContact.None;
            bool inCaustic = false;
            List<MonsterPlacedObjects.Ground>? consecrated = null;
            foreach (ushort row in holders.Keys) standing[row] = null;
            if (shared is not null)
                foreach (var (id, ground) in shared)
                    if (now >= ground.Until) shared.TryRemove(id, out _);
            IEnumerable<MonsterPlacedObjects.Ground> liveGrounds = grounds?.Values ?? Enumerable.Empty<MonsterPlacedObjects.Ground>();
            if (shared is not null) liveGrounds = liveGrounds.Concat(shared.Values);
            if (exposed)
            foreach (var ground in liveGrounds)
            {
                if (now >= ground.Until) continue;
                if (consecrationRow != 0 && ground.BuffRow == consecrationRow
                    && ground.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct) > 0)
                {
                    (consecrated ??= []).Add(ground);
                    continue;
                }
                if (!exposed || Dist(playerAt, ground.At) > ground.Radius) continue;
                if (fireRow != 0 && ground.BuffRow == fireRow) contact |= GroundContact.Burning;
                if (iceRow != 0 && ground.BuffRow == iceRow) contact |= GroundContact.Chilled;
                if (lightningRow != 0 && ground.BuffRow == lightningRow) contact |= GroundContact.Shocked;
                if (causticRow != 0 && ground.BuffRow == causticRow) inCaustic = true;
                if (fireBuff != 0 && ground.BuffRow == fireBuff
                    || iceBuff != 0 && ground.BuffRow == iceBuff
                    || lightningBuff != 0 && ground.BuffRow == lightningBuff
                    || desecrationBuff != 0 && ground.BuffRow == desecrationBuff) continue;
                if (iceRow != 0 && ground.BuffRow == iceRow
                    && ground.Stats.GetValueOrDefault(Stat.MapGroundIceBaseMagnitude) is int chillMag and > 0)
                    groundChill = Math.Max(groundChill, chillMag);
                if (lightningRow != 0 && ground.BuffRow == lightningRow
                    && ground.Stats.GetValueOrDefault(Stat.MapGroundLightningBaseMagnitude) is int shockMag and > 0)
                    groundShock = Math.Max(groundShock, shockMag);
                if (standing.GetValueOrDefault(ground.BuffRow) is { } best)
                {
                    long strength = Strength(ground), strongest = Strength(best);
                    if (strength < strongest || strength == strongest && ground.Id > best.Id) continue;
                }
                standing[ground.BuffRow] = ground;
            }
            // Map Consecrated Ground regenerates hostile monsters standing inside it.
            if (consecrated is not null)
            {
                var lastRef = MapConsecratedTickAt.GetValue(player, _ => [now]);
                double dt = Math.Clamp(now - lastRef[0], 0, 1.0);
                lastRef[0] = now;
                if (dt > 0)
                {
                    foreach (var m in player.Area.Monsters.Values)
                    {
                        if (!m.Hostile || m.Dead || m.Life == 0 || m.Life >= m.MaxLife) continue;
                        var pos = m.Walk.Position(now);
                        int bestRate = 0;
                        foreach (var cg in consecrated)
                            if (Dist(pos, cg.At) <= cg.Radius)
                                bestRate = Math.Max(bestRate, cg.Stats.GetValueOrDefault(Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct));
                        if (bestRate > 0)
                        {
                            uint heal = (uint)Math.Max(1, Math.Round(m.MaxLife * (bestRate / 6000.0) * dt));
                            m.Life = (uint)Math.Min(m.MaxLife, (long)m.Life + heal);
                        }
                    }
                }
            }
            bool onBurning = (contact & GroundContact.Burning) != 0;
            bool burningChanged = player.OnBurningGround != onBurning;
            player.OnBurningGround = onBurning;
            SetGroundContact(player, GroundContactSource.MonsterSkill, contact);
            player.InCausticCloud = inCaustic;
            if (burningChanged && PlayerStat(player, Stat.MovementSpeedPlusPctWhileOnBurningGround) != 0)
            {
                MarkPlayerStats(player, PlayerStatStep.Sources);
                RecomputePoolsAndSpeed(player);
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        if ((groundChill > 0 || groundShock > 0) && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !player.Paused && !InGracePeriod(player))
        {
            bool needChill = groundChill > 0 && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, tickAt) < groundChill;
            bool needShock = groundShock > 0 && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, tickAt) < groundShock;
            if (needChill || needShock)
            {
                var stats = CharacterPlayerStats(player);
                var defences = PlayerElementalDefencesAt(player, tickAt, stats.GetValueOrDefault);
                ApplyPlayerAilmentsLocked(player, tickAt, a =>
                {
                    if (needChill) a.Inflict(PlayerElementalAilments.Kind.Chill, groundChill, .35, tickAt, defences, player.IncomingHitRandom);
                    if (needShock) a.Inflict(PlayerElementalAilments.Kind.Shock, groundShock, .35, tickAt, defences, player.IncomingHitRandom);
                });
            }
        }
        foreach (var (row, ground) in standing)
        {
            if (!ReferenceEquals(player.Area, area)) break;
            var holder = holders.TryGetValue(row, out var h) ? h : holders[row] = new object();
            if (ground is null) { await ReleasePlayerDebuff(player, holder); holders.Remove(row); }
            else
            {
                if (ground.Stats.GetValueOrDefault(Stat.ActionSpeedMinusPctFromChill) is > 0 and var chill
                    && !UnaffectedByGround(player).Chilled)
                {
                    using var mutation = ProjectileMutation(player);
                    double now = AreaTime(player);
                    if (!player.Immune && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now) < chill)
                    {
                        var stats = CharacterPlayerStats(player);
                        var defences = PlayerElementalDefencesAt(player, now, stats.GetValueOrDefault);
                        ApplyPlayerAilmentsLocked(player, now, a => a.Inflict(PlayerElementalAilments.Kind.Chill, chill, .15, now,
                            defences, player.IncomingHitRandom));
                    }
                }
                await HoldPlayerDebuff(player, holder, row, ground.Owner, ground.Stats);
            }
            if (row == ShockedGroundBuff)
                player.ElementalAilments.GroundShockPct = ground is not null && HasPlayerDebuff(player, row)
                    ? (int)Math.Truncate(ground.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPctFromShock)
                        * DamageFactor(PlayerStat(player, Stat.ShockedGroundEffectOnSelfPlusPct))) : 0;
        }
    }

    // A ground's strength: its damage a minute of every type (the grounds of one kind name one type).
    static long Strength(MonsterPlacedObjects.Ground ground) =>
        ground.Stats.Where(s => s.Key == Stat.ActionSpeedMinusPctFromChill
            || GroundDamageStat(s.Key)).Sum(s => (long)s.Value);

    static bool GroundDamageStat(uint stat) => Stats.Name(stat).EndsWith("_damage_taken_per_minute", StringComparison.Ordinal);
}
