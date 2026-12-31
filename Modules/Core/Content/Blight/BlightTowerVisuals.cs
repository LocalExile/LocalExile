using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Blight;

/// <summary>An object drawn for a tower's attack: when it goes, and the tower and target it stays between.</summary>
public sealed record TowerVisual(uint Id, uint Tower, uint Target, double Until, (int X, int Y)? Bursts = null);

/// <summary>The ring drawn around a tower that works on an area, and the radius it is drawn at.</summary>
public readonly record struct TowerRing(uint Id, double Radius);

/// <summary>
/// What a tower's attack looks like. The client draws nothing for a tower's ActionStarted (live test client,
/// 2026-12-28). It draws Shock Nova for an InstantAction of the same skill (Meteor too, but beside its target). The
/// other attacks are objects with the art the client's tables name for the towers, and so are the power a tower gathers
/// before it fires and the ring of a tower that works on an area. None of them deals damage.
/// </summary>
static class BlightTowerVisuals
{
    /// <summary>More are not drawn: a Blighted map can have sixty towers firing at once.</summary>
    const int MostAtOnce = 200;
    /// <summary>Cells from a player within which an attack is drawn.</summary>
    const double SeenWithin = 130;
    const int ShotHeight = 9;

    const string SeismicLast = "BlightPhysCascadeTrapExplosion";
    static readonly string[] SeismicSmall = ["BlightPhysCascadeTrapGround", "BlightPhysCascadeTrapGround2"];
    /// <summary>The radius the Seismic Tower's art is drawn at, in cells (measured on the live test client).</summary>
    const double SeismicArtRadius = 8;
    const string ScoutBeam = "BlightSummonedCopterBeam", SentinelSlam = "BlightSummonedGolemSlam";
    /// <summary>A minion's attack is drawn this long before it hits: then the server forgets it.</summary>
    const double ScoutBeamLead = .2, SentinelSlamLead = .1;
    const string Flame = "BlightFireFlamethrower", FireballBurst = "BlightFireballExplosion";
    const string Meteor = "BlightFireStorm", MeteorBurst = "BlightFireStormImpact";
    /// <summary>The fireball's clip in the air. Its art starts none by itself, and the first is an empty one.</summary>
    const uint FireballFlies = 1;
    const string ArcBurst = "BlightLightningArcImpact", StormStrike = "BlightLightningStorm";
    const string IceWall = "Metadata/Effects/Spells/frostwall/FrostWall";
    const string TowerArt = "Metadata/Effects/Spells/monsters_effects/League_Blight/Tower_Skills/";
    /// <summary>The radius the ring art is drawn at, in cells (measured on the live test client, 2026-12-28).</summary>
    const double RingArtRadius = 20;
    /// <summary>The Meteor Tower's area without Empowering Towers, which its art fits.</summary>
    const double MeteorArtRadius = 18;
    /// <summary>In place of a target: what a tower does itself, so its attack's objects are not taken for it.</summary>
    const uint TowerItself = uint.MaxValue;
    /// <summary>In place of a target: a Flamethrower Tower's flame, which burns on and turns.</summary>
    const uint TowerFlame = uint.MaxValue - 1;

    // The caches follow ClientTables.CacheKey, as the other client table caches in Modules/Core/Content do
    // (BreachFlesh.partnerCache, AbyssLich.noPartyScaling): rebuilt when the tables' generation changes.
    sealed record KeyedCache<T>(object Key, T Value);
    static volatile KeyedCache<Dictionary<string, ushort>>? beamsCache;
    static volatile KeyedCache<Dictionary<string, string>>? artCache;
    static volatile KeyedCache<ushort?>? petrifiedCache;

    static Dictionary<string, ushort> Beams
    {
        get
        {
            object key = ClientTables.CacheKey;
            var current = beamsCache;
            if (current is not null && ReferenceEquals(current.Key, key)) return current.Value;
            var built = Blight("MiscBeams", row => (ushort)row.Index);
            beamsCache = new(key, built);
            return built;
        }
    }

    static Dictionary<string, string> Art
    {
        get
        {
            object key = ClientTables.CacheKey;
            var current = artCache;
            if (current is not null && ReferenceEquals(current.Key, key)) return current.Value;
            var built = Blight("MiscAnimated", row => row.TextOrNull("AOFile") ?? "");
            artCache = new(key, built);
            return built;
        }
    }

    static Dictionary<string, T> Blight<T>(string table, Func<ClientRow, T> value)
    {
        var rows = new Dictionary<string, T>();
        foreach (var row in ClientTables.TableOrEmpty(table))
            if (row.TextOrNull("Id") is { } id && id.StartsWith("Blight", StringComparison.Ordinal))
                rows.TryAdd(id, value(row));
        return rows;
    }

    static ushort? Petrified
    {
        get
        {
            object key = ClientTables.CacheKey;
            var current = petrifiedCache;
            if (current is not null && ReferenceEquals(current.Key, key)) return current.Value;
            ushort? built = null;
            foreach (var row in ClientTables.TableOrEmpty("BuffDefinitions"))
                if (row.TextOrNull("Id") == "petrified") { built = (ushort)row.Index; break; }
            petrifiedCache = new(key, built);
            return built;
        }
    }

    /// <summary>The art of a tower gathering power, and the seconds from its start to its release.</summary>
    static (string Art, double Release)? Gathering(string tower) => tower switch
    {
        "StunningTower1" or "StunningTower2" or "StunningTower3" => ("on_act_phys/stun_act.ao", 2.5),
        "PetrificationTower" => ("on_act_phys/petrify_act.ao", 1),
        // Their sounds tell which is whose: "aoe" plays the Fireball Tower's, "proj" the Meteor Tower's.
        "FlameTower1" or "FlameTower2" or "FlameTower3" => ("on_act_fire/spellcast_aoe.ao", 2.4),
        "MeteorTower" => ("on_act_fire/spellcast_proj.ao", 2.4),
        _ => null,
    };

    /// <summary>The ring of a tower that works on an area, and what the tower shows when it starts to.</summary>
    static (string Ring, string? Start)? Aura(string tower) => tower switch
    {
        "BuffTower1" or "BuffTower2" or "BuffTower3" => ("buff_aura/aura_tower.ao", null),
        "BuffPlayersTower" => ("buff_aura/aura_player.ao", "buff_on_act/playerbuff_act.ao"),
        "WeakenEnemiesTower" => ("buff_aura/aura_enemy.ao", "buff_on_act/enemydebuff_act.ao"),
        "TemporalTower" => ("temporal/rig.ao", null),
        _ => null,
    };

    /// <summary>Whether it is time to show the tower gathering power for its next attack.</summary>
    public static bool Gathers(Spot spot, string tower, double now) => Gathering(tower) is { } art
        && spot.NextFire - now is var left && left <= art.Release && left >= art.Release / 2
        && spot.Gathered != spot.NextFire;

    /// <summary>Shows a tower gathering power, so that it lets go as it fires again. A tower that fires faster than
    /// the art plays gets it faster, and none when it has less than half of the time.</summary>
    public static async Task Gather(Player player, Defence d, Spot spot, string tower, double now)
    {
        if (Gathering(tower) is not { } art) return;
        double next;
        lock (d)
        {
            if (!Gathers(spot, tower, now)) return;
            next = spot.NextFire;
        }
        double left = next - now;
        uint id = await Draw(player, d, spot.Id, TowerArt + art.Art, (spot.X, spot.Y), 0, now, left + .9, 1,
            TowerItself);
        if (id == 0) return;
        lock (d) spot.Gathered = next;
        if (art.Release / left is > 1.02 and var speed)
            await BlightEncounter.Shared(player, member =>
                SendWorldRecord(member, id, InstanceProtocol.AnimationUpdate(id, 0, 0, (float)speed), null));
    }

    /// <summary>Draws the rings of the standing towers that work on an area, as wide as they reach, and takes away
    /// those of towers that are gone.</summary>
    public static async Task Rings(Player player, Defence d, BlightTowers.TowerLayout? towers, double now)
    {
        if (towers is { RingsShown: true } || player.Instance is not { } instance
            || LiveAreaPlayer(player, instance) is not { } live) return;
        List<(uint Tower, uint Id)> gone = [];
        List<(uint Tower, (int X, int Y) At, string Art, string? Start, double Radius)> drawn = [];
        lock (d)
        {
            if (towers is not null && d.Towers != towers) return;
            var standing = new HashSet<uint>();
            foreach (var (spot, tower, radius) in towers?.Auras ?? [])
            {
                if (Aura(tower.Id) is not { } aura) continue;
                standing.Add(spot.Id);
                bool had = d.TowerRings.TryGetValue(spot.Id, out var ring);
                if (had && ring.Radius == radius) continue;
                if (had) gone.Add((spot.Id, ring.Id));
                drawn.Add((spot.Id, (spot.X, spot.Y), aura.Ring, had ? null : aura.Start, radius));
            }
            foreach (var (tower, ring) in d.TowerRings)
                if (!standing.Contains(tower)) gone.Add((tower, ring.Id));
        }
        // The defence ticks one at a time. Record each accepted change so a failed send leaves only the
        // outstanding work for the next tick. An upgrade can change a spot's id while the send awaits.
        foreach (var (tower, id) in gone)
        {
            if (!await Retire(live, id)) return;
            lock (d) d.TowerRings.Remove(tower);
        }
        foreach (var (tower, at, art, start, radius) in drawn)
        {
            lock (d) if (d.Towers != towers) return;
            uint id = instance.World.TakeObjectId();
            byte[] ring = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, TowerArt + art) { Scale = (float)(radius / RingArtRadius) }.Blob());
            if (!await Publish(live, id, () => ring, wake: true)) return;
            lock (d) d.TowerRings[tower] = new(id, radius);
            if (start is not null)
                await Draw(live, d, tower, TowerArt + start, at, 0, now, 2.5, 1, TowerItself);
        }
        lock (d)
            if (towers is not null && d.Towers == towers) towers.RingsShown = true;
    }

    /// <summary>Removes what has ended (all of it when the defence is over), and lets a fireball burst where it
    /// lands. The tick does that, not a timer of the shot: so it comes whoever has left in between, and after a module
    /// reload.</summary>
    public static async Task Step(Player player, Defence d, double now)
    {
        await ShowPetrified(player, d, now);
        List<TowerVisual>? ended = null;
        lock (d)
        {
            foreach (var visual in d.TowerVisuals)
                if (now >= visual.Until) (ended ??= []).Add(visual);
            if (ended is null) return;
        }
        foreach (var visual in ended)
        {
            if (!await Retire(player, visual.Id)) continue;
            lock (d) d.TowerVisuals.Remove(visual);
            if (visual.Bursts is { } at && double.IsFinite(now))
                await Effect(player, d, visual.Tower, FireballBurst, at, 0, now, .9);
        }
    }

    /// <summary>Turns a Stone Gaze Tower's targets to stone on the client, and back.</summary>
    static async Task ShowPetrified(Player player, Defence d, double now)
    {
        if (Petrified is not { } row) return;
        List<(uint Id, ushort Buff)>? added = null, removed = null;
        lock (d)
        {
            foreach (var ((id, key), until) in d.TimedControls)
                if (key == BlightTowers.PetrifiedStatsKey && until > now && !d.StoneBuffs.ContainsKey(id))
                {
                    if (++d.NextTowerBuffInstance == 0) d.NextTowerBuffInstance = 1;
                    (added ??= []).Add((id, d.NextTowerBuffInstance));
                }
            foreach (var (id, buff) in d.StoneBuffs)
                if (d.TimedControls.GetValueOrDefault((id, BlightTowers.PetrifiedStatsKey)) <= now)
                    (removed ??= []).Add((id, buff));
        }
        var area = player.Area;
        bool Alive(uint id) => area.Monsters.TryGetValue(id, out var monster) && !monster.Dead;
        foreach (var (id, buff) in added ?? [])
        {
            if (!Alive(id) || !await BlightEncounter.TryShared(player, member =>
                SendWorldRecord(member, id, () => InstanceEntities.AddBuff(id, buff, row)))) continue;
            lock (d) d.StoneBuffs[id] = buff;
        }
        foreach (var (id, buff) in removed ?? [])
        {
            if (Alive(id) && !await BlightEncounter.TryShared(player, member =>
                SendWorldRecord(member, id, () => InstanceEntities.RemoveBuff(id, buff)))) continue;
            lock (d) d.StoneBuffs.Remove(id);
        }
    }

    /// <summary>The client draws the skill itself, with no clip of the tower.</summary>
    public static Task Instant(Player player, Spot spot, int empower, (int X, int Y) at)
    {
        int tier = Math.Clamp(empower, 0, 3);
        ushort skill = spot.SkillIds.Length > tier ? spot.SkillIds[tier] : (ushort)0;
        if (skill == 0) return Task.CompletedTask;
        return BlightEncounter.Shared(player, member => SendWorldRecord(member, spot.Id,
            InstanceProtocol.InstantAction(spot.Id, skill, at.X, at.Y, triggered: true), null));
    }

    /// <summary>An Arcing Tower's lightning, from one target of the chain to the next.</summary>
    public static async Task Arc(Player player, Defence d, Spot spot, uint from, (int X, int Y) start, uint to,
        (int X, int Y) end, double now)
    {
        await Beam(player, d, spot, "BlightLightningArc", from, start, to, end, now, .35, keep: false);
        await Effect(player, d, spot.Id, ArcBurst, end, 0, now, .6);
    }

    /// <summary>A Chilling Tower's beam to a target. The beam stays while the tower keeps hitting it.</summary>
    public static Task Chill(Player player, Defence d, Spot spot, uint to, (int X, int Y) end, double now) =>
        Beam(player, d, spot, "BlightIceSiphonBeam", spot.Id, (spot.X, spot.Y), to, end, now, 1.2, keep: true);

    static Task Beam(Player player, Defence d, Spot spot, string art, uint from, (int X, int Y) start, uint to,
        (int X, int Y) end, double now, double seconds, bool keep)
    {
        if (!Beams.TryGetValue(art, out ushort row)) return Task.CompletedTask;
        if (keep && Extend(d, spot.Id, to, now + seconds)) return Task.CompletedTask;
        const float world = BeamEffectObject.WorldPerCell;
        return Create(player, d, spot, to, now, seconds, id => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
            new BeamEffectObject(start.X, start.Y, from, end.X * world, end.Y * world, to, row).Blob()));
    }

    /// <summary>A burst of a Seismic Tower's cascade: the ground breaks, and light falls on the last one. The small
    /// ones leave half of the effects to other towers: one tower shows about fifty at once.</summary>
    public static async Task Quake(Player player, Defence d, SeismicBurst burst, double radius, double now)
    {
        if (!player.Layout.WalkableFor(burst.At.X, burst.At.Y, 0)) return;
        lock (d)
            if (!burst.Last && d.TowerVisuals.Count >= MostAtOnce / 2) return;
        await Effect(player, d, burst.Tower.Id, burst.Last ? SeismicLast : SeismicSmall[burst.Step % 2], burst.At,
            Facing(burst.Tower, burst.At), now, 1.1, (float)(radius / SeismicArtRadius));
    }

    /// <summary>The beam of a Scout Tower's minion to what it attacks, and the slam of a Sentinel Tower's. The client
    /// plays only the minion's own movement.</summary>
    public static async Task MinionShots(Player player, Defence d, Spot spot, bool scouts, bool sentinel, double now)
    {
        if (!scouts && !sentinel) return;
        uint[] minions;
        lock (d) minions = [.. spot.Minions];
        foreach (uint id in minions)
        {
            if (!player.Minions.Attacks.TryGetValue(id, out var attack)
                || now < attack.ContactAt - (scouts ? ScoutBeamLead : SentinelSlamLead)) continue;
            lock (d)
            {
                if (d.MinionShots.GetValueOrDefault(id) == attack.ContactAt) continue;
                d.MinionShots[id] = attack.ContactAt;
            }
            var to = attack.Target.Walk.Position(now);
            if (scouts)
                await Beam(player, d, spot, ScoutBeam, id, attack.Monster.Walk.Position(now), attack.TargetId, to, now,
                    .6, keep: false);
            else
                await Effect(player, d, spot.Id, SentinelSlam, to, 0, now, 1.5);
        }
    }

    /// <summary>A Flamethrower Tower's flame, turned to its target for as long as the tower fires.</summary>
    public static async Task Flames(Player player, Defence d, Spot spot, (int X, int Y) at, double now)
    {
        float angle = Facing(spot, at);
        uint burning;
        lock (d)
            burning = d.TowerVisuals.Find(visual => visual.Tower == spot.Id && visual.Target == TowerFlame)?.Id ?? 0;
        if (burning == 0)
        {
            await Effect(player, d, spot.Id, Flame, (spot.X, spot.Y), angle, now, .8, target: TowerFlame);
            await Draw(player, d, spot.Id, TowerArt + "on_act_fire/flamethrower_act.ao", (spot.X, spot.Y), 0, now,
                2.2, 1, TowerItself);
            return;
        }
        Extend(d, spot.Id, TowerFlame, now + .8);
        await BlightEncounter.Shared(player, member =>
            SendWorldRecord(member, burning, InstanceProtocol.Orientation(burning, angle), null));
    }

    /// <summary>A Fireball or Freezebolt Tower's projectile, and the fireball's burst where it lands.</summary>
    public static async Task Shot(Player player, Defence d, Spot spot, (int X, int Y) at, bool fire, double now)
    {
        double cells = Math.Max(1, Dist((spot.X, spot.Y), at));
        double seconds = cells / (fire ? 104 : 100);
        string type = fire ? "Metadata/Projectiles/BlightFireball" : "Metadata/Projectiles/BlightFreezeProjectile";
        var height = ProjectileHeight.Flight(player.SurfaceSteps(spot.X, spot.Y), null, ShotHeight);
        var landing = ProjectileHeight.Flight(player.SurfaceSteps(at.X, at.Y), null, ShotHeight);
        uint shot = await Create(player, d, spot, 0, now, seconds, id => CreateProjectileObject(id,
            new ProjectileObject(type, spot.X, spot.Y, Facing(spot, at), Height: height.ObjectHeight)),
            wake: false, bursts: fire ? at : null);
        if (shot == 0) return;
        await BlightEncounter.Shared(player, member =>
            SendWorldRecord(member, shot, landing.MoveTo(shot, at.X, at.Y, (float)seconds), null));
        if (!fire) return;
        await BlightEncounter.Shared(player, member =>
            SendWorldRecord(member, shot, InstanceProtocol.AnimationUpdate(shot, 0, FireballFlies, 1), null));
    }

    /// <summary>One strike of a Lightning Storm Tower's storm. A storm has fifteen of them a second or more, so they
    /// leave half of the effects to other towers.</summary>
    public static Task Strike(Player player, Defence d, uint tower, (int X, int Y) at, double now)
    {
        lock (d)
            if (!d.Spots.ContainsKey(tower) || d.TowerVisuals.Count >= MostAtOnce / 2) return Task.CompletedTask;
        return Effect(player, d, tower, StormStrike, at, 0, now, .8);
    }

    /// <summary>A Meteor Tower's meteor: a mark on the ground, then the meteor, one second after it.</summary>
    public static Task Fall(Player player, Defence d, Spot spot, (int X, int Y) at, double radius, double now) =>
        Effect(player, d, spot.Id, Meteor, at, 0, now, 1.3, (float)(radius / MeteorArtRadius));

    /// <summary>A Meteor Tower's meteor lands, and what it leaves burning.</summary>
    public static async Task Land(Player player, Defence d, TowerMeteor meteor, double now)
    {
        await Effect(player, d, meteor.Tower.Id, MeteorBurst, meteor.At, 0, now, 2.5,
            (float)(meteor.Radius / MeteorArtRadius));
        if (meteor.BurningMs <= 0 || GroundKindOf("Fire") is not { } fire) return;
        double seconds = meteor.BurningMs / 1000.0;
        float scale = fire.ArtCells > 0 ? (float)(MeteorArtRadius / fire.ArtCells) : 1;
        await Create(player, d, meteor.Tower.Id, meteor.At, 0, now, seconds, id => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
            new GroundEffectObject(meteor.At.X, meteor.At.Y, fire.ArtRow, fire.Art, (float)seconds)
            {
                Scale = scale,
            }.Blob()));
    }

    /// <summary>A minion tower's summons: the tower at work, and each minion coming out of the ground.</summary>
    public static async Task Summon(Player player, Defence d, Spot spot, string tower,
        IEnumerable<(int X, int Y)> cells, double now)
    {
        var (art, act) = tower switch
        {
            "FlyingMinionTower" => ("BlightMinionAirSupportSummon", "on_act_minions/copter_act.ao"),
            "TankyMinionTower" => ("BlightMinionTankSummon", "on_act_minions/tanky_act.ao"),
            _ => ("BlightMinionFodderSummon", null),
        };
        if (act is not null)
            await Draw(player, d, spot.Id, TowerArt + act, (spot.X, spot.Y), 0, now, 2.5, 1, TowerItself);
        foreach (var cell in cells) await Effect(player, d, spot.Id, art, cell, 0, now, 2);
    }

    /// <summary>A Glacial Cage: a ring of ice that blocks nobody, for as long as the enemies in it are held.</summary>
    public static async Task Cage(Player player, Defence d, Spot spot, (int X, int Y) at, double radius, double seconds,
        double now)
    {
        const int walls = 12;
        for (int i = 0; i < walls; i++)
        {
            double angle = i * Math.Tau / walls;
            var cell = (X: at.X + (int)Math.Round(radius * Math.Cos(angle)),
                Y: at.Y + (int)Math.Round(radius * Math.Sin(angle)));
            if (!player.Layout.WalkableFor(cell.X, cell.Y, 0)) continue;
            await Create(player, d, spot, 0, now, seconds, id => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(IceWall),
                ProjectileSession.TemporaryWallBlob(cell.X, cell.Y, (float)angle, blocking: false)));
        }
    }

    static Task Effect(Player player, Defence d, uint tower, string art, (int X, int Y) at, float angle, double now,
        double seconds, float scale = 1, uint target = 0) =>
        !Art.TryGetValue(art, out string? file) || file.Length == 0 ? Task.CompletedTask
            : Draw(player, d, tower, file, at, angle, now, seconds, scale, target);

    static Task<uint> Draw(Player player, Defence d, uint tower, string file, (int X, int Y) at, float angle,
        double now, double seconds, float scale = 1, uint target = 0) =>
        Create(player, d, tower, at, target, now, seconds, id => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, file) { Rotation = angle, Scale = scale }.Blob()));

    static float Facing(Spot spot, (int X, int Y) at) => (float)Math.Atan2(at.X - spot.X, -(at.Y - spot.Y));

    static bool Extend(Defence d, uint tower, uint target, double until)
    {
        lock (d)
        {
            int index = d.TowerVisuals.FindIndex(visual => visual.Tower == tower && visual.Target == target);
            if (index < 0) return false;
            d.TowerVisuals[index] = d.TowerVisuals[index] with { Until = until };
            return true;
        }
    }

    static Task<uint> Create(Player player, Defence d, Spot spot, uint target, double now, double seconds,
        Func<uint, byte[]> make, bool wake = true, (int X, int Y)? bursts = null) =>
        Create(player, d, spot.Id, (spot.X, spot.Y), target, now, seconds, make, wake, bursts);

    static async Task<uint> Create(Player player, Defence d, uint tower, (int X, int Y) at, uint target, double now,
        double seconds, Func<uint, byte[]> make, bool wake = true, (int X, int Y)? bursts = null)
    {
        if (player.Instance is not { } instance) return 0;
        uint id;
        lock (d)
        {
            if (d.Phase is Phase.Won or Phase.Lost || d.TowerVisuals.Count >= MostAtOnce) return 0;
            bool seen = false;
            foreach (var member in d.Viewers) seen |= Dist(at, member.Walk.Position(now)) <= SeenWithin;
            if (!seen) return 0;
            id = instance.World.TakeObjectId();
        }
        if (!await Publish(player, id, () => make(id), wake)) return 0;
        lock (d) d.TowerVisuals.Add(new(id, tower, target, now + seconds, bursts));
        return id;
    }

    static Task<bool> Publish(Player player, uint id, Func<byte[]> make, bool wake)
    {
        // RecordDirect matches the shared create by content. SendWorldCreate copies the bytes for each writer.
        byte[]? payload = null;
        return BlightEncounter.TryShared(player, member =>
        {
            // A viewer who joined after a direct write committed may already have the replay.
            if (Program.ViewOf.Value == member && (member.Connection.IsAreaObjectPublished(id)
                || member.Area.Owned && member.Area.Delta.HasCreateFor(id, member))) return Task.FromResult(true);
            return SendWorldCreate(member, id, () => payload ??= make(), wake: wake, awaitBirth: false);
        });
    }

    static Task<bool> Retire(Player player, uint id)
    {
        // Retiring a shared object on a direct write also queues its removal for the framed viewers.
        var objects = player.Area.Objects;
        bool shared = Program.ViewOf.Value is null && objects.IsTracked(id);
        return BlightEncounter.TryShared(player, member =>
            shared && Program.ViewOf.Value == member && !objects.IsTracked(id)
                ? Task.FromResult(true) : TrySendWorldRemoval(member, id));
    }
}
