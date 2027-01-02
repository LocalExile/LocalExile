using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

namespace GameServer.Modules.Shrines;

/// <summary>The shrine daemons' own spells, independent of the player's spell and minion modifiers.</summary>
public static class ShrineNovaRules
{
    public sealed record Spell(int Effect, string Daemon, int Radius, int RadiusPercent, double CastSeconds,
        double Interval, int GroundCount, int GroundRadius, double GroundSeconds, DamageType Element);

    public static Spell Describe(SkillCatalog skills, bool cold, bool claimed)
    {
        int effect = cold ? claimed ? 102 : 101 : claimed ? 1068 : 1067;
        string daemon = (cold ? claimed ? 2921 : 2920 : claimed ? 2919 : 2918).ToString();
        var own = skills.EffectStats(effect, 1).ToDictionary(s => s.Item1, s => s.Item2);
        int Get(uint key) => own.GetValueOrDefault(key);
        // Monster ShockNova's contact (0x141404c60) scales a hardcoded 26-cell circle. It is NOT NewShockNova,
        // the player's gem action with a separate annulus. Its derived radius percentage is client stat 0x1591.
        int radius = SkillArea.Radius(cold ? Get(Stat.ActiveSkillBaseAreaOfEffectRadius) : 26, Get, true);
        double cast = skills.CastTimeMs(effect) / 1000.0;
        return new(effect, daemon, radius, SkillArea.RadiusPercent(Get, true), cast,
            Math.Max(cast, (Monsters.Find(daemon)?.AttackMs ?? 1000) / 1000.0),
            cold ? 1 : Get(Stat.ShockNovaPlacesXGroundLightningPatches), cold ? radius : 6,
            Get(Stat.BaseSkillEffectDuration) / 1000.0, cold ? DamageType.Cold : DamageType.Lightning);
    }

    public static double HitDelay(Spell spell, double distance) => spell.CastSeconds
        + (spell.Element == DamageType.Cold ? IceNovaRing.Reach(distance, spell.Radius, 0) : 0);
}

/// <summary>Publish a real shrine daemon's action so the native client selects, scales and animates its nova.
/// Server contacts follow the release and, for Ice Nova, its expanding ring. Ground remains at the cast location.</summary>
abstract class ShrineNovaEffect(bool cold) : IShrineEffect
{
    sealed class Cast((int X, int Y) at, double began)
    {
        public (int X, int Y) At = at;
        public double Began = began;
        public bool Ground;
        public readonly HashSet<uint> HitMonsters = [];
        public readonly HashSet<Player> HitPlayers = [];
    }
    sealed record Ground((int X, int Y) At, int Radius, double Until, uint Object);
    readonly List<Cast> casts = [];
    readonly List<Ground> grounds = [];
    readonly List<EntityId> groundScratch = [];
    uint daemon;
    double nextCast;
    ShrineNovaRules.Spell? profile;

    public async Task Tick(ShrineContext ctx, ShrineInstance shrine)
    {
        var player = ctx.Player;
        if (player.Closed || player.LeavingArea) return;
        bool standing = shrine.State == ShrineState.Inactive;
        var spell = profile ??= ShrineNovaRules.Describe(SkillsFor(player), cold, !standing);
        double now = ctx.Now;
        if (now >= nextCast)
        {
            var at = standing ? shrine.At : player.Walk.Position(now);
            if (await Start(player, shrine, spell, at, now))
            {
                casts.Add(new(at, now));
                nextCast = now + spell.Interval;
            }
        }

        foreach (var cast in casts.ToArray())
        {
            double elapsed = now - cast.Began;
            if (elapsed < spell.CastSeconds) continue;
            if (!cast.Ground)
            {
                cast.Ground = true;
                PlaceGround(player, spell, cast.At, cast.Began + spell.CastSeconds);
            }
            double radius = cold ? spell.Radius * Math.Clamp((elapsed - spell.CastSeconds) / IceNovaRing.Seconds(0), 0, 1) : spell.Radius;
            var variety = Monsters.Find(spell.Daemon);
            if (variety is not null && Monsters.BaseDamage(variety, ShrineManager.AreaLevel(player)) is { } damage)
            {
                var packet = DamagePacket.Of(spell.Element, damage.Item1, damage.Item2);
                if (standing)
                    await ShrineManager.HitPlayers(player, cast.At, radius, spell.Element, packet,
                        peer => cast.HitPlayers.Add(peer));
                else
                {
                    (uint Id, SpawnedMonster Monster)[] targets;
                    targets = [.. player.Area.MonstersNear(cast.At, radius).Where(p => p.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                        && Dist(p.Value.Walk.Position(now), cast.At) <= radius && cast.HitMonsters.Add(p.Key))
                        .Select(p => (p.Key, p.Value))];
                    foreach (var (id, monster) in targets)
                    {
                        int dealt;
                        if (monster.Dead || monster.Invulnerable) continue;
                        var mitigated = DamageModel.Mitigate(packet.Roll(AreaRng(player)), type => MonsterHitResistance(monster, type, default));
                        dealt = MonsterTakesMitigated(monster, mitigated, spell: true);
                        if (dealt <= 0 || !await HitMonster(player, id, monster, dealt, cold ? "shrine Ice Nova" : "shrine Shock Nova", log: false)) continue;
                        if (!monster.Dead && monster.Life > 0)
                            monster.Ailments.Inflict(DamagePacket.Of(spell.Element, dealt, dealt), false,
                                monster.MaxLife, now, _ => 0, name => monster.Effects[name], AreaRng(player));
                    }
                }
            }
            if (elapsed >= spell.CastSeconds + (cold ? IceNovaRing.Seconds(0) : 0)) casts.Remove(cast);
        }
        await MaintainGround(player, standing, now);
    }

    async Task<bool> Start(Player player, ShrineInstance shrine, ShrineNovaRules.Spell spell, (int X, int Y) at, double now)
    {
        var catalog = SkillsFor(player);
        ushort skillId = (ushort)(catalog.ActionHash(spell.Effect)!.Value & 0x3fff);
        if (daemon == 0)
        {
            if (Monsters.Find(spell.Daemon) is not { Supported: true } variety) return false;
            var stats = catalog.EffectStats(spell.Effect, 1).ToDictionary(s => s.Item1, s => s.Item2);
            var action = new MonsterAttack(skillId, spell.CastSeconds, spell.Radius, DamagePacket.Empty) { Spell = true };
            foreach (var (key, value) in action.InPlaceSkillStats()) stats[key] = value;
            void Set(uint name, int value) { stats[name] = value; }
            Set(Stat.ActiveSkillAreaOfEffectRadius, spell.Radius);
            Set(Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, spell.RadiusPercent);
            var skill = catalog.FindByRow(skillId, spell.Effect, 1, [.. stats.Select(p => (p.Key, p.Value))]);
            if (skill is null) return false;
            daemon = await SpawnMonster(player, variety,
                ShrineManager.AreaLevel(player), MonsterRarity.Normal, at.X, at.Y, friendly: true, log: false, alone: false, scripted: true,
                ownedSkills: [skill], placement: MonsterPlacement.Established,
                owned: (_, m) =>
                {
                    m.NoRewards = true;
                    m.Attack = null;
                    m.SummonerId = shrine.ObjectId;
                    m.EncounterStats = new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };
                });
            if (daemon == 0) return false;
        }
        if (!player.Area.Monsters.TryGetValue(daemon, out var monster)) { daemon = 0; return false; }
        monster.Walk.Teleport(at.X, at.Y, now);
        await SendWorldRecord(player, daemon,
            [.. InstanceProtocol.ActionStarted(daemon, at.X, at.Y, at.X, at.Y, skillId, 0xffff, player.MonsterOrderFlags),
                .. InstanceProtocol.ActionEnded(daemon)], $"shrine nova {spell.Effect}, radius {spell.Radius}");
        return true;
    }

    void PlaceGround(Player player, ShrineNovaRules.Spell spell, (int X, int Y) at, double now)
    {
    for (int i = 0; i < spell.GroundCount; i++)
    {
        // The claimed lightning daemon leaves ONE patch, underneath its caster. The standing one scatters five.
        double angle = i * Math.PI * 2 / Math.Max(1, spell.GroundCount);
        int ring = spell.GroundCount == 1 ? 0 : spell.Radius / 2;
        var spot = (X: at.X + (int)Math.Round(Math.Cos(angle) * ring), Y: at.Y + (int)Math.Round(Math.Sin(angle) * ring));
        if (player.Layout.Walkable is { } walk && !walk(spot.X, spot.Y)) continue;
        int existing = grounds.FindIndex(g => g.At == spot && g.Until > now);
        if (existing >= 0) { grounds[existing] = grounds[existing] with { Until = now + spell.GroundSeconds }; continue; }
        uint id = player.TakeObjectId();
        string art = cold ? "Metadata/Effects/Spells/ground_effects/ice/ice.ao"
            : "Metadata/Effects/Spells/ground_effects/lightning/lightning_ground_01.ao";
        var obj = new EffectObject(spot.X, spot.Y, art)
            { Flags0 = EffectObject.FixedRotation, Scale = spell.GroundRadius / (cold ? 4f : 6f) };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            obj.Blob()), null, WorldId: id, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
        grounds.Add(new(spot, spell.GroundRadius, now + spell.GroundSeconds, id));
    }
    }

    readonly Dictionary<Player, object> groundHolders = [];

    async Task MaintainGround(Player player, bool standing, double now)
    {
        if (grounds.Count == 0 && groundHolders.Count == 0) return;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var ground = grounds[i];
            if (ground.Until <= now)
            {
                grounds.RemoveAt(i);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(ground.Object), null, WorldId: ground.Object, RemovesObject: true));
            }
        }
        if (grounds.Count == 0)
        {
            await ReleaseGroundHolders();
            return;
        }
        var kind = cold ? MonsterElementalAilments.Kind.Chill : MonsterElementalAilments.Kind.Shock;
        int magnitude = cold ? 10 : 15;
        if (!standing)
        {
            using (ProjectileMutation(player, advance: false))
            {
                bool useGrid = player.Area.Driven && now >= player.Area.Grid.HistoryStart;
                for (int g = 0; g < grounds.Count; g++)
                {
                    var ground = grounds[g];
                    if (useGrid)
                    {
                        groundScratch.Clear();
                        player.Area.Grid.NearWalkers(ground.At, ground.Radius + GameArea.WalkSlack, groundScratch);
                        for (int i = 0; i < groundScratch.Count; i++)
                        {
                            if (!player.Area.Monsters.TryGetValue(groundScratch[i].Value, out var monster)) continue;
                            if (monster is { Hostile: true, Dead: false, Life: > 0 }
                                && Dist(ground.At, monster.Walk.Position(now)) <= ground.Radius
                                && (monster.Ailments.Magnitude(kind, now) < magnitude || monster.Ailments.Remaining(kind, now) < .15))
                                monster.Ailments.WithoutDamage(kind, .3, now, _ => 0, name => monster.Effects[name], 1, magnitude);
                        }
                    }
                    else
                    {
                        foreach (var monster in player.Area.Monsters.Values)
                            if (monster is { Hostile: true, Dead: false, Life: > 0 }
                                && Dist(ground.At, monster.Walk.Position(now)) <= ground.Radius
                                && (monster.Ailments.Magnitude(kind, now) < magnitude || monster.Ailments.Remaining(kind, now) < .15))
                                monster.Ailments.WithoutDamage(kind, .3, now, _ => 0, name => monster.Effects[name], 1, magnitude);
                    }
                }
                groundScratch.Clear();
            }
        }
        else
        {
            int generation = groundGeneration;
            if (grounds.Count == 0 || daemon == 0) return;
            ushort row = cold ? ChilledGroundBuff : ShockedGroundBuff;
            var groundStats = cold ? ChilledGroundStats : ShockedGroundStats;
            HashSet<Player> present = [];
            foreach (var peer in ShrineManager.NearbyPlayers(player, (0, 0), double.MaxValue))
            {
                if (groundGeneration != generation || grounds.Count == 0 || daemon == 0) return;
                present.Add(peer);
                // Each player's ailments and walk run on that player's own clock.
                double at = AreaTime(peer);
                var pos = peer.Walk.Position(at);
                bool inside = false;
                for (int g = 0; g < grounds.Count; g++)
                    if (Dist(grounds[g].At, pos) <= grounds[g].Radius) { inside = true; break; }
                if (inside)
                {
                    var holder = groundHolders.TryGetValue(peer, out var existing)
                        ? existing : groundHolders[peer] = new object();
                    try { await SyncHostileGroundBuff(peer, holder, row, daemon, groundStats); }
                    catch (Exception ex) when (IsOutputFailure(peer, ex))
                    {
                        groundHolders.Remove(peer);
                        RetireHeldDebuff(peer, holder);
                        continue;
                    }
                    if (groundGeneration != generation || grounds.Count == 0 || daemon == 0)
                    {
                        groundHolders.Remove(peer);
                        if (peer.Closed || peer.LeavingArea) RetireHeldDebuff(peer, holder);
                        else
                        {
                            try { await ReleasePlayerDebuff(peer, holder); }
                            catch (Exception ex) when (IsOutputFailure(peer, ex))
                            {
                                RetireHeldDebuff(peer, holder);
                            }
                        }
                        return;
                    }
                }
                else if (groundHolders.Remove(peer, out var holder))
                {
                    try { await ReleasePlayerDebuff(peer, holder); }
                    catch (Exception ex) when (IsOutputFailure(peer, ex)) { RetireHeldDebuff(peer, holder); }
                    if (groundGeneration != generation || grounds.Count == 0 || daemon == 0) return;
                }
            }
            if (groundHolders.Count > 0)
            {
                List<Player>? stale = null;
                foreach (var peer in groundHolders.Keys)
                    if (!present.Contains(peer)) (stale ??= []).Add(peer);
                if (stale is not null)
                    for (int i = 0; i < stale.Count; i++)
                        if (groundHolders.Remove(stale[i], out var holder))
                            RetireHeldDebuff(stale[i], holder);
            }
        }
    }

    static bool IsOutputFailure(Player peer, Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException) && Program.OutputEnded(peer));

    static readonly IReadOnlyDictionary<uint, int> ChilledGroundStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 };
    static readonly IReadOnlyDictionary<uint, int> ShockedGroundStats =
        new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 15 };
    int groundGeneration;

    async Task ReleaseGroundHolders(bool retiring = false)
    {
        if (groundHolders.Count == 0) return;
        foreach (var (peer, holder) in groundHolders.ToArray())
        {
            groundHolders.Remove(peer);
            if (retiring || peer.Closed || peer.LeavingArea) RetireHeldDebuff(peer, holder);
            else
            {
                try { await ReleasePlayerDebuff(peer, holder); }
                catch (Exception ex) when (IsOutputFailure(peer, ex)) { RetireHeldDebuff(peer, holder); }
            }
        }
    }

    public Task OnActivation(ShrineContext ctx, ShrineInstance shrine) => Clear(ctx.Player);
    public Task OnExpired(ShrineContext ctx, ShrineInstance shrine) => Clear(ctx.Player);
    public Task OnMapUnload(ShrineContext ctx, ShrineInstance shrine) => Clear(ctx.Player, retiring: true);

    async Task Clear(Player player, bool retiring = false)
    {
        groundGeneration++;
        foreach (var ground in grounds)
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(ground.Object), null, WorldId: ground.Object, RemovesObject: true));
        grounds.Clear(); casts.Clear(); nextCast = 0;
        if (daemon != 0 && player.Area.Monsters.Remove(daemon, out var monster))
        {
            monster.Dead = true; monster.Life = 0; monster.ActionGeneration++;

            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(daemon), "shrine daemon ends", daemon, monster,
                PlayerMinions.OutputKind.Remove, WorldId: daemon, RemovesObject: true));
        }
        daemon = 0;
        await ReleaseGroundHolders(retiring);
    }
}
