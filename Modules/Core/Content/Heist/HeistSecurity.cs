using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Placed Perception alarms and Engineering batteries. The room points specify
/// each actor, including the faction's particular net or tar payload.</summary>
static class HeistSecurity
{
    sealed class Station(uint id, int room, PlacedRoom bounds, bool alarm)
    {
        public readonly uint Id = id;
        public readonly int Room = room;
        public readonly bool Alarm = alarm;
        public bool Inside((int X, int Y) at) =>
            at.X >= bounds.X * 23 && at.X < (bounds.X + bounds.Width) * 23
            && at.Y >= bounds.Y * 23 && at.Y < (bounds.Y + bounds.Height) * 23;
        public double AlarmAt;
        public int Generation;
    }

    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly ConcurrentDictionary<int, Station[]> Wings = [];
        public readonly ConcurrentDictionary<uint, SpawnedMonster> Nets = [];
        public bool Restored;
        public double Next;
    }
    static readonly ConditionalWeakTable<InstanceState, Area> Areas = new();
    static CancellationToken stopping;

    // Totem.ot and AlarmTotem_Base.ot define their own damage reduction in
    // addition to TotemBase.ot. None of these stats come from ModsKeys.
    static MonsterModSet Totem(int less) => new([], [], new(new Dictionary<uint, int>
    {
        [Stat.MonsterInherentDamageTakenPlusPctFinal] = -less,
        [Stat.ImmuneToCurses] = 1,
        [Stat.CannotBeDominated] = 1,
        [Stat.IsTotemObject] = 1
    }));
    static readonly MonsterModSet AlarmMods = Totem(45), TurretMods = Totem(80);

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        stopping = module.Lifetime.Stopping;
        module.Lifetime.Own(MonsterModEffects.HandOverMore([], [], [Stat.MonsterInherentDamageTakenPlusPctFinal]));
        GameEvents.AreaTick.Add(module.Manifest.Id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash)
            ? (p, _) => Tick(p, missions) : null);
    }

    static MonsterKitSkill Skill(Player p, MonsterCatalog.Variety type, byte level)
    {
        var catalog = SkillsFor(p);
        int effect = type.GrantedEffects![0];
        var attack = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, type, level, effect, 0x4000)) with { Effect = effect };
        // The lobbed projectile runtime rolls the three landing locations
        // from the granted spread radius when the angular spread is zero.
        if (attack.Projectile is { SpreadRadius: > 0 } shot)
            attack = attack with { Projectile = shot with { SpreadRadians = 0 } };
        if (type.Row is 8969 or 8973)
        {
            var stats = GolemData.Skill(catalog, type.GrantedEffects[1], level).Stats;
            int Get(uint stat) => stats.GetValueOrDefault(stat);
            int variation = Get(Stat.GroundTarArtVariation);
            var ground = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Get(Stat.BaseMovementVelocityPlusPct) };
            if (Get(Stat.BaseFireDamageToDealPerMinute) is > 0 and var fire)
                ground[Stat.BaseFireDamageTakenPerMinute] = fire;
            if (GroundKindOf("Tar", variation) is { } kind)
                attack = attack with { Ground = new("Tar", variation, ground,
                    SkillArea.Radius((int)Math.Ceiling(kind.ArtCells), Get, spell: true), Get(Stat.BaseSkillEffectDuration) / 1000d) };
        }
        if (type.Row is 7459 or 7460)
        {
            int slow = GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.ApplyTaserDebuffActionSpeedMinusPctOnHit);
            attack = attack with { HitDebuffs = [new(BuffRows.Find("secret_police_taser"),
                new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = slow }, attack.Seconds)] };
        }
        return new(effect, attack, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d);
    }

    // Room points are exact variety IDs. Resolve only Engineering mortars and
    // hidden Perception totems. The Unbreakable map totem has a different kit.
    const string Mortar = "Metadata/Monsters/LeagueHeist/Hazards/Turret/MortarTotem";
    static readonly Lazy<Dictionary<string, MonsterCatalog.Variety>> Stations = new(() =>
        Monsters.All.Where(type => type.Supported && type.GrantedEffects is { Count: > 0 }
            && type.BaseType is Mortar
                or "Metadata/Monsters/LeagueHeist/Hazards/Perception_AlarmTotem/AlarmTotem_Base"
                or "Metadata/Monsters/LeagueHeist/Hazards/Perception_AlarmTotem/AlarmTotem_Thug")
            .ToDictionary(type => type.Id, StringComparer.Ordinal));

    static string Key(int wing) => $"Heist.security.{wing}";

    public static async Task Show(Player p, HeistContractPlan plan)
    {
        if (MapRunOf(p)?.Mods.Get(Stat.MapMonstrousTreasureNoMonsters) > 0) return;
        var instance = p.Instance;
        var area = Areas.GetOrCreateValue(instance);
        bool Current() => !stopping.IsCancellationRequested && !p.Closed && !p.LeavingArea && ReferenceEquals(instance, p.Instance);
        await area.Gate.WaitAsync();
        try
        {
            if (!Current() || area.Wings.ContainsKey(plan.WingIndex)) return;
            string key = Key(plan.WingIndex);
            using var remaining = HoldMonstersRemaining(p);
            var stations = new List<Station>();
            var rooms = HeistTrip.Rooms(p, plan);
            for (int room = 0; room < rooms.Count; room++)
            {
                var placed = rooms[room];
                foreach (var point in placed.Room.Points)
                {
                    if (!Stations.Value.TryGetValue(point.Name, out var type)) continue;
                    bool alarm = type.BaseType != Mortar;
                    var (x, y, angle) = AreaObjects.Place(placed, point.X, point.Y, point.Angle);
                    string slot = $"{key}.{room}.{x}.{y}";
                    if (!instance.ContentState.TryGetValue(slot, out var saved) || !uint.TryParse(saved, out uint id))
                    {
                        id = await SpawnMonster(p, type, plan.AreaLevel, MonsterRarity.Normal, x, y, rotation: angle,
                            extraMods: alarm ? AlarmMods : TurretMods,
                            unrisen: false, instanceOwned: true, scripted: true, nonBlocking: true, bulk: true,
                            placement: MonsterPlacement.Established, extraKit: [Skill(p, type, plan.AreaLevel)],
                            ownedCurrent: Current,
                            ownedAdmission: () => instance.SetState(slot),
                            owned: (created, m) =>
                            {
                                m.ExcludedFromRemaining = m.NoRewards = true;
                                m.DamageImmune = alarm;
                                instance.ContentState[slot] = created.ToString();
                            });
                        if (!Current()) return;
                    }
                    if (id == 0) continue;
                    var station = new Station(id, room, placed, alarm);
                    if (alarm && p.Area.Monsters.TryGetValue(id, out var active))
                    {
                        station.AlarmAt = active.BusyUntil;
                        station.Generation = active.ActionGeneration;
                    }
                    stations.Add(station);
                }
            }
            area.Wings[plan.WingIndex] = [.. stations];
            instance.SetState(key);
        }
        finally { area.Gate.Release(); }
    }

    static bool Nearby((int X, int Y) a, (int X, int Y) b, double radius) =>
        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) <= radius * radius;

    // The reveal distance isn't in the exported skill (estimate).
    const int RevealRadius = 50;

    // The totem skill's ExecuteGEAL row (93) pulses over __col5 and dispatches
    // "increase_alert N" in thousandths of the bar, the unit HeistChests.Weight uses
    // (poewiki: one pulse adds about 15-20%). A pulse isn't a monster kill, so the
    // "from killing monsters" bonus doesn't apply.
    static readonly ConcurrentDictionary<int, (int Radius, int Alert)> Pulses = [];
    static (int Radius, int Alert) Pulse(Player p, int effect) => Pulses.GetOrAdd(effect, e =>
    {
        string id = SkillsFor(p).BehaviourVariation(e).ToString();
        if (ClientTables.Table("ExecuteGEAL").First("Id", id) is not { } row) return default;
        var match = System.Text.RegularExpressions.Regex.Match(row.TextOrNull("ScriptCommand") ?? "", @"increase_alert (\d+)");
        return (row.Int("__col5"), match.Success ? int.Parse(match.Groups[1].Value) : 0);
    });
    static float Alert(Player p, HeistContractPlan plan, int effect) =>
        HeistCrew.Alert(p, plan, Pulse(p, effect).Alert / 1000f);

    static async Task Tick(Player p, HeistMissionController missions)
    {
        if (p.Closed || p.LeavingArea || p.Paused || !IsMonsterRunner(p) || HeistTrip.Current(p) is not { } run) return;
        var area = Areas.GetOrCreateValue(p.Instance);
        double now = AreaTime(p);
        if (area.Next > now) return;
        area.Next = now + .1;
        if (!area.Restored)
        {
            area.Restored = true;
            foreach (var plan in run.Wings)
                if (p.Instance.HasState(Key(plan.WingIndex))) await Show(p, plan);
            foreach (var (id, m) in p.Area.Monsters)
                if (m.Variety?.Row is 7459 or 7460 && m.Scripted && m.Kit.Count > 0
                    && m.KitReadyAt.ContainsKey(m.Kit[0].Effect)) area.Nets[id] = m;
        }
        if (area.Wings.IsEmpty && area.Nets.IsEmpty) return;
        await Step(p, area, run.Wings, missions, p.Frames.MemberCount == 1 ? [p] : p.Frames.Players(), now);
    }

    static async Task Step(Player p, Area area, IReadOnlyList<HeistContractPlan> wings,
        HeistMissionController missions, Player[] party, double now)
    {
        await TickNets(p, area, party, now);
        foreach (var plan in wings)
        {
            if (!area.Wings.TryGetValue(plan.WingIndex, out var stations) || stations.Length == 0) continue;
            var mission = missions.For(p, plan);
            int slot = HeistCrew.Slot(plan, 2);
            uint rogue = slot >= 0 && slot < plan.Wing.Crew.Count ? HeistWingGuards.CompanionId(p, plan, plan.Wing.Crew[slot]) : 0;
            foreach (var site in stations)
            {
                if (!p.Area.Monsters.TryGetValue(site.Id, out var m) || m.Dead || m.Kit.Count == 0) continue;
                if (m.Asleep)
                {
                    // AlarmTotem_Base.ot interrupts the wind-up on sleep.
                    if (site.Alarm) site.AlarmAt = m.BusyUntil = 0;
                    continue;
                }
                var here = m.Walk.Position(now);
                var skill = m.Kit[0];
                if (site.Alarm)
                {
                    if (mission.LockdownFinished || mission.LockdownActive) continue;
                    if (m.DamageImmune && p.Area.Monsters.TryGetValue(rogue, out var scout)
                        && !scout.Dead && Nearby(here, scout.Walk.Position(now), RevealRadius))
                    {
                        m.DamageImmune = false;
                        await SetMonsterStateAsync(p, site.Id, m, "hidden_totem", 0);
                    }
                    if (site.AlarmAt != 0)
                    {
                        if (now < site.AlarmAt) continue;
                        site.AlarmAt = m.BusyUntil = 0;
                        if (site.Generation == m.ActionGeneration) await missions.RaiseAlert(p, plan, Alert(p, plan, skill.Effect));
                        continue;
                    }
                }
                else if (!HeistHazards.TurretsActive(p, plan, site.Room)) continue;
                if (now < m.KitReadyAt.GetValueOrDefault(skill.Effect) || now < m.FlinchUntil) continue;
                foreach (var peer in party)
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
                    var aim = peer.Walk.Position(now);
                    if (!site.Inside(aim) || !Nearby(here, aim, site.Alarm ? Pulse(p, skill.Effect).Radius : skill.Attack.Range)) continue;
                    int generation = ++m.ActionGeneration;
                    var attack = skill.Attack;
                    ushort sequence = m.NextSequence();
                    m.KitReadyAt[skill.Effect] = now + Math.Max(skill.CooldownSeconds, attack.Seconds);
                    if (site.Alarm)
                    {
                        site.Generation = generation;
                        site.AlarmAt = m.BusyUntil = now + attack.Seconds;
                    }
                    await SendWorldRecord(peer, site.Id, InstanceProtocol.ActionStarted(site.Id, here.X, here.Y,
                        aim.X, aim.Y, attack.SkillId, sequence, peer.MonsterOrderFlags), $"Heist {m.Label} casts {skill.Effect}");
                    if (attack.Projectile is not null)
                        Fire(peer, plan, site, m, skill, generation, sequence, aim, now);
                    break;
                }
            }
        }
    }

    static void Fire(Player p, HeistContractPlan plan, Station site, SpawnedMonster m, MonsterKitSkill skill,
        int generation, ushort sequence, (int X, int Y) aim, double now)
    {
        var attack = skill.Attack;
        var session = ProjectilesFor(p);
        session.Advance();
        var instance = p.Instance;
        double release = now + MonsterLaunchDelay(attack, attack.Release?.Fraction ?? .5, attack.Seconds);
        session.Schedule(GameServer.Core.Projectiles.ProjectileRuntime.Time(release),
            () => !stopping.IsCancellationRequested && MonsterActionCurrent(p, site.Id, m, generation)
                && HeistHazards.TurretsActive(p, plan, site.Room),
            () =>
            {
                var use = MonsterProjectileUse(session, site.Id, m, attack, attack.Projectile!, generation,
                    orderedAim: aim, sequence: sequence);
                if (attack.Effect is not (11531 or 11532) || use.Payload is not HostileProjectileOffense shot) return use;
                // Ground effects belong to the actual landing cells, even after a dodge.
                return use with { Payload = shot with { OnEnd = at => Net(p, instance, plan, skill, at) } };
            });
    }

    static async Task Net(Player p, InstanceState instance, HeistContractPlan plan, MonsterKitSkill turret, (int X, int Y) at)
    {
        // The projectile outbox may complete after a transfer or module reload.
        bool Current() => !stopping.IsCancellationRequested && !p.Closed && !p.LeavingArea && ReferenceEquals(instance, p.Instance);
        if (!Current() || Monsters.Find(turret.Effect == 11532 ? "7460" : "7459") is not { Supported: true } type) return;
        var area = Areas.GetOrCreateValue(instance);
        var skill = Skill(p, type, plan.AreaLevel);
        uint created = await SpawnMonster(p, type, plan.AreaLevel, MonsterRarity.Normal, at.X, at.Y,
            unrisen: false, instanceOwned: true, scripted: true, nonBlocking: true, placement: MonsterPlacement.Established,
            extraKit: [skill], ownedCurrent: Current, owned: (id, m) =>
            {
                m.DamageImmune = m.ExcludedFromRemaining = m.NoRewards = true;
                // No exported daemon lifetime. Keep one volley active until the next.
                m.BusyUntil = AreaTime(p) + turret.CooldownSeconds;
                m.KitReadyAt[skill.Effect] = AreaTime(p) + skill.Attack.Seconds;
                area.Nets[id] = m;
            });
        if (Current() && area.Nets.TryGetValue(created, out var net))
            await AnimateNet(p, created, net, "Emerge");
    }

    // TaserNet.ot explicitly binds Emerge and Emerge2 to the two net clips.
    // Its geometry spell has no animation of its own.
    static Task AnimateNet(Player p, uint id, SpawnedMonster net, string action)
    {
        if (net.Asleep || SkillsFor(p).ActionSkillId(action) is not { } skill) return Task.CompletedTask;
        var at = net.Walk.Position(AreaTime(p));
        return SendWorldRecord(p, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y,
            skill, net.NextSequence(), 0x0800, id), $"Heist charged net {action}");
    }

    static async Task TickNets(Player p, Area area, Player[] party, double now)
    {
        if (area.Nets.IsEmpty) return;
        foreach (var (id, m) in area.Nets)
        {
            var skill = m.Kit[0];
            if (now >= m.BusyUntil || m.Dead)
            {
                if (!m.Dead && !m.Asleep && !double.IsPositiveInfinity(m.KitReadyAt[skill.Effect])
                    && SkillsFor(p).MonsterContactPool(m.Variety!.Id, "Emerge2") is [{ LengthMs: > 0 } clip, ..]
                    && now < m.BusyUntil + clip.LengthMs / 1000d)
                {
                    m.ExtendBusy(m.BusyUntil + clip.LengthMs / 1000d);
                    m.KitReadyAt[skill.Effect] = double.PositiveInfinity;
                    await AnimateNet(p, id, m, "Emerge2");
                    continue;
                }
                area.Nets.TryRemove(id, out _);
                m.Dead = true;
                m.Life = 0;
                m.ActionGeneration++;
                p.Area.Monsters.Remove(id);
                p.Instance.World.MonsterOrigins.TryRemove(id, out _);
                p.Area.MonstersVersion++;
                await SendWorldRemoval(p, id, "Heist charged net expired");
                continue;
            }
            if (m.Asleep || now < m.KitReadyAt[skill.Effect]) continue;
            m.KitReadyAt[skill.Effect] = now + skill.Attack.Seconds;
            var here = m.Walk.Position(now);
            double radius = MonsterMortarRadius();
            foreach (var peer in party)
                await ArenaHazards.Hit(peer, id, m, skill.Attack, at => Nearby(at, here, radius),
                    () => MonsterPresent(peer, id, m), actorSource: false);
        }
    }
}
