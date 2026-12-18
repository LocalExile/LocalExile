using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>One Shaper encounter's pursuing Anomalies and cold Vortex ground. Step/Spawn are serialized by the
/// encounter runner; Clear/Stop invalidate send-gate callbacks before retiring objects in the original area.</summary>
sealed class ShaperAnomaly(uint bossId, SpawnedMonster boss)
{
    // Read-in-build choice: MonsterVarieties 5253 owns 2684/5824. Its exact normal encounter caller is unestablished;
    // standalone 5254/5825 and influence 5256/5257/5827 are separate variants, not interchangeable fallbacks.
    internal const string VarietyId = "Metadata/Monsters/Anomaly/Anomaly";
    internal const int ExplosionEffect = 2684, VortexEffect = 5824;
    const ushort ExplosionSkill = 0x4000, VortexSkill = 0x4001, VortexArtRow = 167;
    const string VortexArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/TheShaper/super_blackhole/rig.ao";
    // The Wiki gives only relative Vortex frequency by phase. P2/P3 values are development estimates,
    // not recovered timings. P1 stays at 12 seconds; P2 is 1.5x and P3 3x as frequent.
    // Speed is SpawnMonster's native variety estimate, including its speed roll; anomaly.act movement_speed 224
    // is not a measured server pursuit speed.
    internal const double SpawnSeconds = 12, OrbSeconds = 45, ContactRadius = 5, ArmSeconds = .6;
    const double Phase2SpawnSeconds = 8, Phase3SpawnSeconds = 4;
    const double MoveSeconds = .35, SpawnRadius = 30, CorpseSeconds = 1.5;
    const int MaxOrbs = 6;
    // 5824 is infinite_skill_effect_duration: server patches last until Clear/Stop. A finite one-day art clock
    // avoids an Infinity in the native ground task; this development wire ceiling is not gameplay expiry.
    const float GroundVisualSeconds = 86400;

    sealed class Orb(uint id, SpawnedMonster body, double born, (int X, int Y) at,
        MonsterAttack hit, double radius, double coldPerSecond, double minionFactor)
    {
        internal readonly uint Id = id;
        internal readonly SpawnedMonster Body = body;
        internal readonly double Expires = born + OrbSeconds;
        internal readonly MonsterAttack Hit = hit;
        internal readonly double Radius = radius, ColdPerSecond = coldPerSecond, MinionFactor = minionFactor;
        internal (int X, int Y) Previous = at;
        internal double NextMove, ArmedAt = double.NaN, RemoveAt = double.PositiveInfinity;
        internal bool Exploded;
    }
    sealed record Patch(uint Id, (int X, int Y) At, double Radius, double ColdPerSecond, double MinionFactor);
    readonly object gate = new();
    readonly List<Orb> orbs = [];
    readonly List<Patch> patches = [];
    readonly Dictionary<Player, ArenaHazards.Exposure> exposures = [];
    GameArea? area;
    Action<uint>? forgetOrigin;
    volatile bool stopped;
    int epoch, spawnSerial, spawnPhase = -1;
    double nextSpawn = double.NaN;

    /// <summary>active=false clears hazards; allowSpawns=false only suppresses automatic creation. current must mean
    /// the encounter lifetime/epoch, not its action, busy timer or rotation. Existing orbs continue during debug pauses.</summary>
    internal async Task Step(Player player, double now, IEnumerable<Player> watchers, Func<bool> current,
        bool active = true, bool allowSpawns = true)
    {
        if (stopped) return;
        Bind(player);
        var peers = Live(watchers);
        if (!active || !Current(epoch, current) || peers.Length == 0) { await Clear(player); return; }
        if (peers.All(p => p.Paused))
        {
            lock (gate)
                foreach (var exposure in exposures.Values) exposure.Last = double.NaN;
            return;
        }
        var actor = peers.FirstOrDefault(p => !p.Paused) ?? player;
        int generation = epoch;
        bool Still() => Current(generation, current);
        Orb[] snapshot;
        lock (gate) snapshot = [.. orbs];
        foreach (var orb in snapshot)
        {
            if (!Still()) return;
            if (orb.Body.Dead || orb.Body.Life == 0 || now >= orb.RemoveAt || !orb.Exploded && now >= orb.Expires)
            { Remove(orb); continue; }
            if (orb.Exploded) continue;
            var at = orb.Body.Walk.Position(now);
            if (!double.IsNaN(orb.ArmedAt))
            {
                if (now >= orb.ArmedAt) await Explode(actor, orb, peers, Still, now);
                continue;
            }
            var target = peers.Where(p => !p.Paused && !InGracePeriod(p))
                .OrderBy(p => ArenaHazards.Distance(p.Walk.Position(now), at)).FirstOrDefault();
            if (target is null) continue;
            var aim = target.Walk.Position(now);
            if (SegmentDistance(aim, orb.Previous, at) <= ContactRadius) await Arm(actor, orb, Still);
            else if (now >= orb.NextMove) await Move(actor, orb, aim, Still);
            orb.Previous = at;
        }
        if (!Still()) return;
        await Ground(peers, now, Still);
        if (!Still()) return;
        int phase = Math.Clamp(boss.LifePhases?.Completed ?? 0, 0, 2);
        double spawnSeconds = SpawnSecondsForPhase(phase);
        if (spawnPhase != phase)
        {
            spawnPhase = phase;
            nextSpawn = now + spawnSeconds;
        }
        if (double.IsNaN(nextSpawn) || !allowSpawns) nextSpawn = now + spawnSeconds;
        if (allowSpawns && now >= nextSpawn)
        {
            nextSpawn = now + spawnSeconds; // No catch-up burst after a paused/unwatched encounter.
            await Spawn(actor, now, peers, current);
        }
    }

    /// <summary>One-shot encounter/debug creation. The optional cell overrides placement policy only, not lifetime
    /// and native-body admission checks. No player-item Volatile Anomaly state or effect is reused.</summary>
    internal async Task<bool> Spawn(Player player, double now, IEnumerable<Player> watchers, Func<bool> current,
        (int X, int Y)? at = null)
    {
        if (stopped) return false;
        Bind(player);
        var peers = Live(watchers);
        int generation = epoch;
        bool Still() => Current(generation, current);
        if (!Still() || peers.Length == 0 || Monsters.Find(VarietyId) is not { Supported: true } variety) return false;
        lock (gate) if (orbs.Count >= MaxOrbs) return false;
        var actor = peers.FirstOrDefault(p => !p.Paused);
        if (actor is null || !ReferenceEquals(actor.Area, area)) return false;
        var point = at ?? SpawnAt(actor, now);
        if (!actor.Layout.WalkableFor(point.X, point.Y, 0) || actor.Barrier.Contains(point)) return false;
        var catalog = SkillsFor(actor);
        var native = GolemData.Skill(catalog, VortexEffect, boss.Level).Stats;
        int Read(uint key) => native.GetValueOrDefault(key);
        int effectLevel = catalog.MonsterEffectLevel(VortexEffect, boss.Level);
        var hit = BossKits.AttackFor(actor, variety, boss.Level, VortexEffect, VortexSkill) with
        {
            Damage = catalog.HitDamage(VortexEffect, effectLevel), Seconds = ArmSeconds, Effect = VortexEffect,
            Scripted = true, NoContact = false, Projectile = null, Ground = null,
        };
        int baseRadius = Read(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        if (baseRadius <= 0) baseRadius = Read(Stat.ActiveSkillBaseAreaOfEffectRadius);
        double radius = SkillArea.Radius(Math.Max(1, baseRadius), Read, spell: true);
        double cold = Math.Max(0, Read(Stat.BaseColdDamageToDealPerMinute)) / 60d;
        double minionFactor = Math.Max(0, 1 + Read(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d);
        var suicide = BossKits.AttackFor(actor, variety, boss.Level, ExplosionEffect, ExplosionSkill) with
        { Seconds = ArmSeconds, Scripted = true, NoContact = true };
        var skills = new[]
        {
            catalog.FindByRow(ExplosionSkill, ExplosionEffect, catalog.MonsterEffectLevel(ExplosionEffect, boss.Level),
                AtlasBosses.SkillStatsFor(actor, variety, boss.Level, ExplosionEffect, suicide)),
            catalog.FindByRow(VortexSkill, VortexEffect, effectLevel,
                AtlasBosses.SkillStatsFor(actor, variety, boss.Level, VortexEffect, hit)),
        }.OfType<GrantedSkill>().ToArray();
        if (skills.Length != 2) return false;
        uint created = await SpawnMonster(actor, variety, boss.Level, MonsterRarity.Normal, point.X, point.Y,
            scripted: true, instanceOwned: true, nonBlocking: true, unrisen: false, mods: MonsterModSet.None,
            ownedSkills: skills, ownedCurrent: () => Still() && ReferenceEquals(actor.Area, area),
            owned: (id, body) =>
            {
                body.NoRewards = true;
                body.DamageImmune = true;
                body.Attack = null; // Only this helper drives it, never ordinary melee/AI fallback.
                var orb = new Orb(id, body, AreaTime(actor), body.Walk.Position(AreaTime(actor)), hit, radius, cold, minionFactor);
                lock (gate)
                {
                    if (Still()) orbs.Add(orb);
                    else { RetireBody(orb); RetireObjects([id]); }
                }
            });
        if (created == 0) return false;
        if (!Still())
        {
            Orb? stale;
            lock (gate) stale = orbs.FirstOrDefault(o => o.Id == created);
            if (stale is not null) Remove(stale);
            else
            {
                // SpawnMonster writes its replay origin after invoking owned; a concurrent Stop may already have
                // retired the body inside that callback. Drop the subsequently written origin as well.
                forgetOrigin?.Invoke(created);
                RetireObjects([created]);
            }
            return false;
        }
        Console.WriteLine($"[gateway] [Shaper] 0x{bossId:x} Anomaly 0x{created:x} at ({point.X}, {point.Y}), native 5253/5824");
        return true;
    }

    void Bind(Player player)
    {
        lock (gate)
        {
            if (area is not null) return;
            area = player.Area;
            var world = player.Instance.World;
            forgetOrigin = id => { world.MonsterOrigins.TryRemove(id, out _); };
        }
    }
    Player[] Live(IEnumerable<Player> watchers) => [.. watchers.Where(p => !p.Closed && !p.LeavingArea
        && p.PlayerLife > 0 && ReferenceEquals(p.Area, area)).Distinct()];
    bool Current(int generation, Func<bool> current) => !stopped && generation == Volatile.Read(ref epoch)
        && CurrentGameWork && !boss.Dead && boss.Life > 0 && current();

    static double SpawnSecondsForPhase(int phase) => phase switch
    {
        0 => SpawnSeconds,
        1 => Phase2SpawnSeconds,
        _ => Phase3SpawnSeconds,
    };

    (int X, int Y) SpawnAt(Player player, double now)
    {
        var centre = boss.Walk.Position(now);
        for (int attempt = 0; attempt < 16; attempt++)
        {
            double angle = ++spawnSerial * 2.399963229728653;
            var at = player.Layout.Near(((int)Math.Round(centre.X + Math.Cos(angle) * SpawnRadius),
                (int)Math.Round(centre.Y + Math.Sin(angle) * SpawnRadius)));
            if (player.Layout.WalkableFor(at.X, at.Y, 0) && !player.Barrier.Contains(at)) return at;
        }
        return centre;
    }
    static async Task Move(Player player, Orb orb, (int X, int Y) aim, Func<bool> current)
    {
        int action = ++orb.Body.ActionGeneration;
        await SendMonsterAction(player, orb.Id, orb.Body, action, () =>
        {
            if (!current() || orb.Exploded || !double.IsNaN(orb.ArmedAt)) return null;
            double now = AreaTime(player);
            var here = orb.Body.Walk.Position(now);
            var to = ArenaHazards.Toward(here, aim, Math.Max(3, orb.Body.Walk.Speed * MoveSeconds));
            if (player.Connection.LockstepClient && !LockstepTakesMove(here, to)) return null;
            orb.Body.Walk.Order(to.X, to.Y, now);
            orb.NextMove = now + MoveSeconds;
            ushort sequence = player.Connection.LockstepClient ? orb.Body.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(orb.Id, here.X, here.Y, to.X, to.Y,
                AtlasBosses.MoveSkill, sequence, player.MonsterOrderFlags);
        }, "Shaper Anomaly pursues");
    }
    static async Task Arm(Player player, Orb orb, Func<bool> current)
    {
        int action = ++orb.Body.ActionGeneration;
        await SendMonsterAction(player, orb.Id, orb.Body, action, () =>
        {
            if (!current() || orb.Exploded || !double.IsNaN(orb.ArmedAt)) return null;
            double now = AreaTime(player);
            var at = orb.Body.Walk.Position(now);
            orb.Body.Walk.Order(at.X, at.Y, now);
            orb.ArmedAt = now + ArmSeconds;
            orb.Body.BusyUntil = orb.ArmedAt;
            EmergeStartsLocked(player, orb.Body, ArmSeconds);
            orb.ArmedAt = orb.Body.BusyUntil;
            ushort sequence = player.Connection.LockstepClient ? orb.Body.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(orb.Id, at.X, at.Y, at.X, at.Y,
                VortexSkill, sequence, player.MonsterOrderFlags, orb.Id);
        }, "Shaper Anomaly arms");
        if (!double.IsNaN(orb.ArmedAt) && current())
            await SendWorldRecord(player, orb.Id, InstanceProtocol.ActionEnded(orb.Id), null, still: current);
    }
    async Task Explode(Player player, Orb orb, Player[] peers, Func<bool> current, double now)
    {
        if (!current() || orb.Exploded) return;
        var at = orb.Body.Walk.Position(now);
        int action = ++orb.Body.ActionGeneration;
        bool sent = await SendMonsterAction(player, orb.Id, orb.Body, action, () =>
        {
            if (!current() || orb.Exploded) return null;
            orb.Exploded = true;
            orb.RemoveAt = AreaTime(player) + CorpseSeconds;
            ushort sequence = player.Connection.LockstepClient ? orb.Body.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(orb.Id, at.X, at.Y, at.X, at.Y,
                ExplosionSkill, sequence, player.MonsterOrderFlags, orb.Id);
        }, "Shaper Anomaly explodes");
        if (!sent || !current()) return;
        await SendWorldRecord(player, orb.Id, InstanceProtocol.ActionEnded(orb.Id), null, still: current);
        // 2684 is the native suicide action; 5824 supplies the cold hit and persistent Vortex. The hit uses normal
        // defences once. The ground uses ArenaHazards.Ground, never pseudo-DoT made from repeated monster hits.
        if (!orb.Hit.Damage.IsZero)
            foreach (var peer in peers)
            {
                if (!current()) return;
                await ArenaHazards.Hit(peer, orb.Id, orb.Body, orb.Hit,
                    position => ArenaHazards.Distance(position, at) <= orb.Radius,
                    () => current() && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0
                        && ReferenceEquals(peer.Area, area), orb.MinionFactor);
            }
        if (!current()) return;
        uint ground = player.TakeObjectId();
        var patch = new Patch(ground, at, orb.Radius, orb.ColdPerSecond, orb.MinionFactor);
        lock (gate)
        {
            if (!current()) return;
            patches.Add(patch); // Track before awaiting creation so Stop/Clear can also retire in-flight admission.
        }
        var kind = GroundKindOf("Maelstrom", 3);
        float scale = kind is { ArtCells: > 0 } ? (float)(orb.Radius / kind.ArtCells) : 1;
        bool GroundCurrent() => current() && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area);
        bool created = await SendWorldCreate(player, ground, () => GroundCurrent()
            ? InstanceEntities.CreateObject(ground, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                new GroundEffectObject(at.X, at.Y, VortexArtRow, VortexArt, GroundVisualSeconds) { Team = 1, Scale = scale }.Blob())
            : null, "Shaper cold Vortex ground", still: GroundCurrent, wake: true, awaitBirth: false);
        if (!created || !current())
        {
            lock (gate) patches.Remove(patch);
            RetireObjects([ground]);
        }
        // The ground patch has its own lifetime. The white orb body is only the carrier for the cast and must vanish
        // as soon as that patch is admitted, rather than remaining as a corpse for CorpseSeconds afterwards.
        Remove(orb);
    }
    async Task Ground(Player[] peers, double now, Func<bool> current)
    {
        Patch[] snapshot;
        lock (gate)
        {
            snapshot = [.. patches];
            foreach (var gone in exposures.Keys.Where(p => !peers.Contains(p)).ToArray()) exposures.Remove(gone);
        }
        foreach (var peer in peers)
        {
            ArenaHazards.Exposure exposure;
            lock (gate)
            {
                if (!current()) return;
                if (!exposures.TryGetValue(peer, out exposure!)) exposures[peer] = exposure = new();
            }
            if (peer.Paused || InGracePeriod(peer)) { exposure.Last = double.NaN; continue; }
            await ArenaHazards.Ground(peer, exposure, now, (at, minion) =>
            {
                // Same-kind patches do not stack: take the strongest contribution covering this target.
                double cold = 0;
                foreach (var patch in snapshot)
                    if (ArenaHazards.Distance(at, patch.At) <= patch.Radius)
                        cold = Math.Max(cold, patch.ColdPerSecond * (minion ? patch.MinionFactor : 1));
                return DamagePacket.Of(DamageType.Cold, cold, cold);
            }, () => current() && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0
                && ReferenceEquals(peer.Area, area));
        }
    }

    /// <summary>Reusable phase/death reset. Cancels admitted callbacks and fractional DoT carry first, then removes
    /// bodies/ground from the captured original area even if the old driver has already changed areas.</summary>
    internal Task Clear(Player player)
    {
        Bind(player);
        Orb[] bodies;
        uint[] ground;
        lock (gate)
        {
            Interlocked.Increment(ref epoch);
            bodies = [.. orbs]; ground = [.. patches.Select(p => p.Id)];
            orbs.Clear(); patches.Clear(); exposures.Clear(); nextSpawn = double.NaN; spawnPhase = -1;
        }
        foreach (var orb in bodies) RetireBody(orb);
        RetireObjects([.. bodies.Select(o => o.Id), .. ground]);
        return Task.CompletedTask;
    }
    /// <summary>Terminal synchronous shutdown/module-unload retirement. A stopped helper never resumes; each new
    /// encounter needs its own helper and owns no global player/area state belonging to another encounter.</summary>
    internal void Stop()
    {
        stopped = true;
        Orb[] bodies;
        uint[] ground;
        lock (gate)
        {
            Interlocked.Increment(ref epoch);
            bodies = [.. orbs]; ground = [.. patches.Select(p => p.Id)];
            orbs.Clear(); patches.Clear(); exposures.Clear(); nextSpawn = double.NaN; spawnPhase = -1;
        }
        foreach (var orb in bodies) RetireBody(orb);
        RetireObjects([.. bodies.Select(o => o.Id), .. ground]);
    }
    void Remove(Orb orb)
    {
        lock (gate) orbs.Remove(orb);
        RetireBody(orb);
        RetireObjects([orb.Id]);
    }
    void RetireBody(Orb orb)
    {
        orb.Body.ActionGeneration++;
        orb.Body.Dead = true;
        orb.Body.Life = 0;
        if (area is { } target) CancelMonsterAction(target, orb.Body);
        forgetOrigin?.Invoke(orb.Id);
    }
    void RetireObjects(uint[] ids)
    {
        if (ids.Length == 0 || area is not { } target) return;
        void RemoveFrom(GameArea original)
        {
            foreach (uint id in ids)
            {
                original.Monsters.Remove(id);
                original.Delta.Add(id, InstanceProtocol.RemoveObject(id), null, AreaDelta.Kind.Remove);
            }
        }
        if (target.Owned) RemoveFrom(target);
        else target.Defer(RemoveFrom);
    }
    static double SegmentDistance((int X, int Y) point, (int X, int Y) from, (int X, int Y) to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = dx * dx + dy * dy;
        double t = length > 0 ? Math.Clamp(((point.X - from.X) * dx + (point.Y - from.Y) * dy) / length, 0, 1) : 0;
        double x = point.X - from.X - t * dx, y = point.Y - from.Y - t * dy;
        return Math.Sqrt(x * x + y * y);
    }
}
