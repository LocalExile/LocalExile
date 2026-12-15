using System.Globalization;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

static partial class HeistHazards
{
    const string Laser = "GSLaserTripwireBeam", Mine = "HeistGeometrySpell_Landmine", Rune = "HeistGeometrySpell_RunicWard";
    const ushort SkillId = 0x4000;

    static GrantedSkill[]? Skills(Player p, HeistContractPlan plan, Site site)
    {
        string[] names = site.Name switch
        {
            "Disarm_Landmine" => [Mine, Mine + "Green", Mine + "Red"],
            "Tripwire" or "Tripwire_Multi" => [Laser],
            _ => [],
        };
        if (names.Length == 0) return null;
        var catalog = SkillsFor(p);
        var skills = new List<GrantedSkill>();
        foreach (var name in names)
        {
            int row = catalog.EffectRow(name);
            if (row >= 0 && catalog.FindByRow((ushort)(SkillId + skills.Count), row,
                    catalog.MonsterEffectLevel(row, plan.AreaLevel)) is { } skill)
                skills.Add(skill);
        }
        return skills.ToArray();
    }

    static MonsterAttack Attack(SkillCatalog catalog, string name, byte level, double radius)
    {
        int effect = catalog.EffectRow(name);
        var native = GolemData.Skill(catalog, effect, level);
        int Get(uint stat) => native.Stats.GetValueOrDefault(stat);
        var damage = name == Rune
            ? DamagePacket.Of(DamageType.Lightning, Get(Stat.SpellMinimumBaseLightningDamage), Get(Stat.SpellMaximumBaseLightningDamage))
            : DamagePacket.Of(DamageType.Fire, Get(Stat.SpellMinimumBaseFireDamage), Get(Stat.SpellMaximumBaseFireDamage));
        return new(SkillId, catalog.CastMs(effect) / 1000d, radius, damage.Scale(native.Multiplier))
            { Spell = true, Scripted = true, Effect = effect };
    }

    // GeometryAttack shape by the effect's behaviour variation: a circle's radius
    // (__col6), or half a beam's width (__col7) around the emitter-receiver segment.
    static double Reach(SkillCatalog catalog, string name)
    {
        var shape = ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(catalog.EffectRow(name))].Single();
        return shape.Int("__col4") == 3 ? shape.Int("__col7") / 2d : shape.Int("__col6");
    }

    // Disarm_Landmine.ot animates landmine_orange.ao; its detonate clip's contact
    // event is when the explosion lands.
    static readonly Lazy<double> MineContact = new(() =>
    {
        const string ao = "metadata/effects/spells/monsters_effects/league_heist/landmine/landmine_orange.ao";
        try
        {
            if (!File.Exists(GamePack.DefaultFile) || GamePack.Default.TryRead(ao) is not { } bytes) return 0;
            string text = TerrainText.Decode(bytes);
            int start = text.IndexOf("animations = '", StringComparison.Ordinal);
            if (start < 0) return 0;
            start += "animations = '".Length;
            using var json = JsonDocument.Parse(text[start..text.IndexOf('\'', start)]);
            foreach (var clip in json.RootElement.EnumerateArray())
                if (clip.GetProperty("name").GetString() == "detonate")
                    foreach (var e in clip.GetProperty("events").EnumerateArray())
                        if (e.GetProperty("name").GetString() == "contact") return e.GetProperty("time").GetDouble();
        }
        catch (IOException) { }
        catch (JsonException) { }
        return 0;
    });

    sealed class Trap(Site site, MonsterAttack attack, byte level, Placement? end)
    {
        public readonly Site Site = site;
        public readonly MonsterAttack Attack = attack;
        public readonly Placement? End = end;
        public readonly SpawnedMonster Source = new(site.Name, new(site.Tile.X, site.Tile.Y, 0), 0, 0, 1)
        {
            ObjectId = site.Id, Level = level, Hostile = true, NoRewards = true, Life = 1,
        };
        public readonly string Spent = $"{site.Group.Key}.spent.{site.Id}";
        public bool Triggered;
        public double Contact;
        public bool Contains((int X, int Y) at)
        {
            double x = at.X - Site.Tile.X, y = at.Y - Site.Tile.Y;
            if (End is { Tile: var target })
            {
                double u = target.X - Site.Tile.X, v = target.Y - Site.Tile.Y;
                double t = Math.Clamp((x * u + y * v) / Math.Max(1, u * u + v * v), 0, 1);
                x -= u * t;
                y -= v * t;
            }
            return x * x + y * y <= Attack.Range * Attack.Range;
        }
    }

    // Single grids have two parallel rows. Rotation alone is ambiguous after
    // mirroring, so translate between their centres. Multi grids bend around
    // corners and the emitter's local forward axis points across the aisle.
    static Dictionary<PlacedTileObject, Placement> LaserEnds(Placement[] tiles)
    {
        var result = new Dictionary<PlacedTileObject, Placement>();
        foreach (var room in tiles.Where(t => t.Name is "Tripwire" or "Tripwire_Multi" or "TripwireTarget").GroupBy(t => t.Room))
        {
            var sources = room.Where(t => t.Name != "TripwireTarget").DistinctBy(t => t.Tile).ToArray();
            var targets = room.Where(t => t.Name == "TripwireTarget").DistinctBy(t => t.Tile).ToArray();
            if (sources.Length == 0 || targets.Length == 0) continue;
            double dx = targets.Average(t => t.Tile.X) - sources.Average(t => t.Tile.X);
            double dy = targets.Average(t => t.Tile.Y) - sources.Average(t => t.Tile.Y);
            var used = new HashSet<PlacedTileObject>();
            foreach (var source in sources)
            {
                const double tile = 23;
                bool bend = source.Name == "Tripwire_Multi";
                double x = source.Tile.X + (bend ? tile * Math.Sin(source.Tile.Rotation) : dx);
                double y = source.Tile.Y + (bend ? -tile * Math.Cos(source.Tile.Rotation) : dy);
                var end = targets.MinBy(t =>
                {
                    double u = x - t.Tile.X, v = y - t.Tile.Y;
                    // Some multi grids have fewer receivers than emitters. Prefer
                    // another receiver within half a tile to doubling a beam.
                    return u * u + v * v + (used.Contains(t.Tile) ? tile * tile / 4 : 0);
                })!;
                used.Add(end.Tile);
                result[source.Tile] = end;
            }
        }
        return result;
    }

    static void BuildTraps(Player p, HeistContractPlan plan, Wing wing, Placement[] tiles)
    {
        var ends = LaserEnds(tiles);
        var catalog = SkillsFor(p);
        foreach (var site in wing.Sites.Values)
        {
            Placement? end = null;
            string effect;
            double range;
            switch (site.Name)
            {
                case "Disarm_Landmine": effect = Mine; break;
                case "CounterThaumaturgy_RunicBlocker": effect = Rune; break;
                case "Tripwire" or "Tripwire_Multi":
                    if (!ends.TryGetValue(site.Tile, out end)) continue;
                    effect = Laser;
                    break;
                default: continue;
            }
            range = Reach(catalog, effect);
            var trap = new Trap(site, Attack(catalog, effect, plan.AreaLevel, range), plan.AreaLevel, end);
            if (site.Name == "Disarm_Landmine" && p.Instance.HasState(trap.Spent))
            {
                trap.Triggered = true;
                if (p.Instance.ContentState.TryGetValue(trap.Spent, out var saved))
                    double.TryParse(saved, CultureInfo.InvariantCulture, out trap.Contact);
            }
            site.Group.Traps.Add(trap);
        }
    }

    static async Task Tick(Player p, HeistMissionController missions)
    {
        if (!IsMonsterRunner(p) || p.Paused || p.LeavingArea || p.Closed || HeistTrip.Current(p) is not { } run) return;
        var instance = p.Instance;
        var area = Areas.GetOrCreateValue(instance);
        if (!area.Restored)
        {
            foreach (var plan in run.Wings)
                if (!area.Wings.ContainsKey(plan.WingIndex) && instance.HasState(Ready(plan)))
                    await HeistBarriers.Show(p, plan, missions.For(instance, plan).LockdownFinished);
            area.Restored = true;
        }
        Player[] party = p.Frames.MemberCount == 1 ? [p] : p.Frames.Players();
        double now = AreaTime(p);
        foreach (var plan in run.Wings)
        {
            if (!area.Wings.TryGetValue(plan.WingIndex, out var wing)) continue;
            foreach (var group in wing.Hazards)
            {
                if (!group.Active(instance, wing.Alarm)) continue;
                // Crossing to the plate at the far edge releases this grid only.
                if (group.Plate is { } plate && SteppedOn(plate) && instance.SetState(group.Key))
                {
                    await Refresh(p, wing, group);
                    continue;
                }
                foreach (var trap in group.Traps)
                {
                    var site = trap.Site;
                    if (site.Name == "Disarm_Landmine")
                    {
                        if (!trap.Triggered)
                        {
                            if (!SteppedOn(site) || !instance.SetState(trap.Spent)) continue;
                            trap.Triggered = true;
                            trap.Contact = now + MineContact.Value;
                            instance.ContentState[trap.Spent] = trap.Contact.ToString("R", CultureInfo.InvariantCulture);
                            await SendWorldRecord(p, site.Id, InstanceProtocol.ActionStarted(site.Id, site.Tile.X, site.Tile.Y,
                                site.Tile.X, site.Tile.Y, SkillId, trap.Source.NextSequence(), p.MonsterOrderFlags),
                                $"Heist mine triggered at ({site.Tile.X}, {site.Tile.Y})");
                            continue;
                        }
                        if (trap.Contact == 0 || now < trap.Contact) continue;
                        trap.Contact = 0;
                        instance.ContentState.TryRemove(trap.Spent, out _);
                        await Change(p, site, site.Shape.States.Set("explode", 1));
                    }
                    foreach (var peer in party)
                    {
                        if (!Present(peer) || InGracePeriod(peer)) continue;
                        var at = peer.Walk.Position(now);
                        if (!trap.Contains(at) || !group.Active(instance, wing.Alarm)) continue;
                        if (site.Name != "Disarm_Landmine")
                        {
                            // Overlapping segments in a row form a single repeating hazard.
                            if (group.NextHit.GetValueOrDefault(peer.Id) > now) continue;
                            group.NextHit[peer.Id] = now + trap.Attack.Seconds;
                        }
                        await ArenaHazards.Hit(peer, site.Id, trap.Source, trap.Attack, trap.Contains,
                            () => Present(peer) && group.Active(instance, wing.Alarm), actorSource: false);
                    }
                }
            }
        }

        bool SteppedOn(Site site)
        {
            foreach (var peer in party)
            {
                if (!Present(peer) || InGracePeriod(peer)) continue;
                var at = peer.Walk.Position(now);
                if (Math.Abs(at.X - site.Tile.X) <= 4 && Math.Abs(at.Y - site.Tile.Y) <= 4) return true;
            }
            return false;
        }

        bool Present(Player peer) => peer.Instance == instance && peer.Connection.PlayerSent && !peer.Closed
            && !peer.LeavingArea && peer.PlayerLife > 0;
    }


    static readonly Lazy<Dictionary<string, ushort>> BeamRows = new(() =>
        ClientTables.Table("MiscBeams").Where(r => r.TextOrNull("Id")?.StartsWith("Heist", StringComparison.Ordinal) == true)
            .ToDictionary(r => r.Text("Id")!, r => checked((ushort)r.Index)));

    static async Task<uint> Visual(Player p, string key, string type, Func<byte[]> blob)
    {
        var instance = p.Instance;
        if (instance.ContentState.TryGetValue(key, out var saved) && uint.TryParse(saved, out uint old)
            && p.Area.Objects.Has(old)) return old;
        uint id = instance.World.TakeObjectId();
        if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob()),
            wake: true, awaitBirth: false)) return 0;
        instance.ContentState[key] = id.ToString();
        return id;
    }

    static async Task Remove(Player p, string key)
    {
        if (p.Instance.ContentState.TryRemove(key, out var saved) && uint.TryParse(saved, out uint id))
            await SendWorldRemoval(p, id);
    }

    static async Task Link(Player p, Site site, int x, int y, uint end, string name, string key)
    {
        if (!BeamRows.Value.TryGetValue(name, out ushort row) || end == 0) return;
        var beam = new BeamEffectObject(site.Tile.X, site.Tile.Y, site.Id,
            x * BeamEffectObject.WorldPerCell, y * BeamEffectObject.WorldPerCell, end, row);
        await Visual(p, key, BeamEffectObject.TypePath, beam.Blob);
    }

    static async Task Effects(Player p, Group group, bool active, bool cleared)
    {
        foreach (var trap in group.Traps)
        {
            if (trap.End is not { Tile: var end }) continue;
            string key = $"Heist.laser.{trap.Site.Id}";
            if (!active)
            {
                await Remove(p, key);
                await Remove(p, key + ".end");
                continue;
            }
            // A free beam follows the viewer. Anchor it to the far emitter in world coordinates.
            var effect = new EffectObject(end.X, end.Y, end.Model) { Rotation = end.Rotation, Awake = true };
            uint id = await Visual(p, key + ".end", EffectObject.TypePath, effect.Blob);
            await Link(p, trap.Site, end.X, end.Y, id, "HeistTripwireLaser", key);
        }
        if (!cleared) return;
        var bridges = group.Sites.Where(s => s.Name == "Engineer_BridgeMarker").ToList();
        while (bridges.Count > 1)
        {
            var start = bridges[0];
            bridges.RemoveAt(0);
            var end = bridges.MinBy(s => Distance(start.Tile, s.Tile))!;
            bridges.Remove(end);
            double span = Math.Sqrt(Distance(start.Tile, end.Tile));
            int length = Math.Clamp((int)Math.Round(span / 21), 1, 7);
            await Link(p, start, end.Tile.X, end.Tile.Y, end.Id, $"HeistEngineerBridge{length}",
                $"Heist.bridge.{start.Id}");
        }
    }

    static string Ready(HeistContractPlan plan) => $"Heist.hazards.{plan.WingIndex}";
}
