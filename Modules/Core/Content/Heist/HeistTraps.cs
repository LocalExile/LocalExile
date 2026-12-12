using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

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

    static void BuildTraps(Player p, HeistContractPlan plan, Wing wing, Placement[] tiles)
    {
        var targets = tiles.Where(t => t.Name == "TripwireTarget").ToLookup(t => t.Room);
        var catalog = SkillsFor(p);
        foreach (var site in wing.Sites.Values)
        {
            Placement? end = null;
            string effect;
            double range;
            switch (site.Name)
            {
                case "Disarm_Landmine": effect = Mine; range = 10; break;
                case "CounterThaumaturgy_RunicBlocker": effect = Rune; range = 4; break;
                case "Tripwire" or "Tripwire_Multi":
                    int room = tiles.First(t => t.Tile == site.Tile).Room;
                    // Prefer a facing pair across the aisle over a closer endpoint in the next row.
                    end = targets[room].Where(t => Distance(site.Tile, t.Tile) > 25).MinBy(t =>
                    {
                        double dx = t.Tile.X - site.Tile.X, dy = t.Tile.Y - site.Tile.Y;
                        double facing = Math.Cos(t.Tile.Rotation - site.Tile.Rotation);
                        double along = dx * Math.Cos(site.Tile.Rotation) + dy * Math.Sin(site.Tile.Rotation);
                        return dx * dx + dy * dy + 1800 * (1 + facing) - 70 * along;
                    });
                    if (end is null) continue;
                    effect = Laser;
                    range = 1.5;
                    break;
                default: continue;
            }
            var trap = new Trap(site, Attack(catalog, effect, plan.AreaLevel, range), plan.AreaLevel, end);
            if (p.Instance.HasState(trap.Spent)) trap.Triggered = true;
            wing.Traps.Add(trap);
            site.Group.Traps.Add(trap);
        }
    }

    static async Task Tick(Player p, HeistMissionController missions)
    {
        if (!IsMonsterRunner(p) || p.Paused || p.LeavingArea || p.Closed || HeistTrip.Current(p) is not { } run) return;
        var instance = p.Instance;
        var area = Areas.GetOrCreateValue(instance);
        var party = p.Frames.MemberCount == 1 ? [p] : p.Frames.Players();
        double now = AreaTime(p);
        foreach (var plan in run.Wings)
        {
            if (!area.Wings.TryGetValue(plan.WingIndex, out var wing))
            {
                if (!instance.HasState(Ready(plan))) continue;
                await Show(p, plan, missions.For(instance, plan).LockdownFinished);
                if (!area.Wings.TryGetValue(plan.WingIndex, out wing)) continue;
            }
            if (wing.Traps.Count == 0) continue;
            foreach (var trap in wing.Traps)
            {
                var site = trap.Site;
                var group = site.Group;
                if (!group.Active(instance, wing.Alarm)) continue;
                if (site.Name == "Disarm_Landmine")
                {
                    if (!trap.Triggered)
                    {
                        bool trigger = false;
                        foreach (var peer in party)
                        {
                            if (!Present(peer) || InGracePeriod(peer)) continue;
                            var at = peer.Walk.Position(now);
                            if (Math.Abs(at.X - site.Tile.X) <= 4 && Math.Abs(at.Y - site.Tile.Y) <= 4) { trigger = true; break; }
                        }
                        if (!trigger || !instance.SetState(trap.Spent)) continue;
                        trap.Triggered = true;
                        // The placed mine's detonate clip contacts at 45 ms.
                        trap.Contact = now + .045021;
                        await SendWorldRecord(p, site.Id, InstanceProtocol.ActionStarted(site.Id, site.Tile.X, site.Tile.Y,
                            site.Tile.X, site.Tile.Y, SkillId, trap.Source.NextSequence(), p.MonsterOrderFlags),
                            $"Heist mine triggered at ({site.Tile.X}, {site.Tile.Y})");
                        continue;
                    }
                    if (trap.Contact == 0 || now < trap.Contact) continue;
                    trap.Contact = 0;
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
