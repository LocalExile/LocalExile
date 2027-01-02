using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

static partial class Sirus
{
    static readonly Store<InstanceState, Fight> Fights = new();
    internal static async Task Tick(Player c)
    {
        if (c.Layout.Id != Area || !CurrentGameWork || !c.Connection.PlayerSent || c.Closed || c.LeavingArea || c.Paused) return;
        var f = Fights.GetValue(c.Instance, _ => new(c));
        await f.Gate.WaitAsync();
        try { await f.Bind(c); if (IsMonsterRunner(c)) await f.Step(c, AreaTime(c)); }
        catch { f.Stop(); throw; }
        finally { f.Exit(); }
    }
    internal static async Task Leaving(Player c)
    {
        if (c.Layout.Id != Area) return;
        if (Fights.TryGetValue(c.Instance, out var fight))
        {
            await fight.Gate.WaitAsync();
            try { fight.Unbind(c); }
            finally { fight.Exit(); }
        }
        await RemoveExposure(c);
    }
    internal static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var f in Fights)
                f.Value.Unload();
            foreach (var e in Exposures) ClearExposure(e.Key);
        }
    }
    internal sealed partial class Fight
    {
        internal readonly SemaphoreSlim Gate = new(1);
        readonly List<Player> players = [];
        readonly HashSet<Player> bound = [];
        readonly HashSet<Player> rulesetSent = [];
        readonly Scene scene;
        readonly GameArea area;
        SpawnedMonster? body;
        uint id, throne, apparition, apparitionDaemon;
        bool initialized, stopped, hazardsCleared, zanaPostFightSpawned;
        volatile bool stopping;
        int cleaned;
        bool IsStopped => stopped || stopping;
        internal void RequestStop() => stopping = true;
        // Stops without blocking ModHost._gate: runs Stop() at once when Gate is free, else when Exit() releases Gate.
        internal void Unload()
        {
            RequestStop();
            TryClean();
        }
        internal void Exit()
        {
            Gate.Release();
            TryClean();
        }
        void TryClean()
        {
            while (stopping && Volatile.Read(ref cleaned) == 0 && Gate.Wait(0))
            {
                try
                {
                    if (Interlocked.Exchange(ref cleaned, 1) == 0) Stop();
                }
                finally { Gate.Release(); }
            }
        }
        int stage, introBeat, rotation, envStage, zanaEmergeStage;
        double deadline, ready, nextApparition, introAt, kiracWoundedAt, deathAt, outsideSince, stormPulseAt;
        /// <summary>Where the throne phase began, where the throne is drifting to, and when he ascended.</summary>
        (int X, int Y) throneDriftFrom, throneGoal;
        double throneAscendAt, throneStepAt;
        bool throneMoving;
        /// <summary>Whether the player has already triggered the one extra intermission for leaving the safe ring
        /// before the final awakened phase (max 4 intermissions total: 3 health gates + 1 out-of-ring).</summary>
        bool outsideAscentUsed;
        // 0 entrance, 1 dialogue, 2 throne, 3 descend, 4 combat, 5 ascend, 6 storm intermission, 7 death, 8 won.
        internal int Stage => stage;
        internal int Round => body?.LifePhases?.Completed ?? 0;
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea);
        static bool Eligible(Player p) => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p);
        bool Awake(Player p, uint actor) => MonsterShown(p, actor) && !MonsterAsleep(p, actor);
        (int X, int Y) Position(double now) => body?.Walk.Position(now) ?? scene.Centre;
        (int X, int Y) ThronePosition(Player c, double now) =>
            throne != 0 && c.Area.Monsters.TryGetValue(throne, out var tm) ? tm.Walk.Position(now) : Position(now);
        async Task MoveThrone(Player c, (int X, int Y) to, double now)
        {
            if (throne == 0 || !c.Area.Monsters.TryGetValue(throne, out var tm)) return;
            var from = tm.Walk.Position(now);
            var dest = c.Layout.Near(to);
            if (Distance(from, dest) < 2) return;
            tm.Walk.Order(dest.X, dest.Y, now);
            await All(throne, InstanceProtocol.ActionStarted(throne, from.X, from.Y, dest.X, dest.Y,
                AtlasBosses.MoveSkill, c.NextActionSequence(), 0x0408), true);
        }
        (int X, int Y) PickThroneGoal(Player c, (int X, int Y) stormAt, double now)
        {
            double toCentre = Distance(stormAt, scene.Centre);
            // In the original fight, Sirus's throne glides out of the newly created storm toward the open western /
            // south-western side of the square ("Sirus Moves To THE LEFT") or back toward the arena centre when far out,
            // never toward the top-right entrance stairs (3.9.2: storms/throne do not block the entrance).
            double[] preferredBearings = [Math.PI * 0.85, -Math.PI * 0.78, Math.PI * 0.45, -Math.PI * 0.45];
            double baseAngle = toCentre >= 36
                ? Math.Atan2(scene.Centre.Y - stormAt.Y, scene.Centre.X - stormAt.X)
                : preferredBearings[(Round + (outsideAscentUsed ? 1 : 0)) % preferredBearings.Length];
            (int X, int Y) best = scene.Centre;
            double bestScore = double.MinValue;
            for (int i = 0; i < 16; i++)
            {
                double offset = (i % 2 == 0 ? 1 : -1) * (i / 2) * 0.22;
                double a = baseAngle + offset;
                foreach (double dist in new[] { 54d, 60d, 48d })
                {
                    var cand = c.Layout.Near((stormAt.X + (int)Math.Round(Math.Cos(a) * dist),
                        stormAt.Y + (int)Math.Round(Math.Sin(a) * dist)));
                    double fromStorm = Distance(cand, stormAt);
                    if (fromStorm < 44) continue;
                    double fromCentre = Distance(cand, scene.Centre);
                    double nearestOther = storms.Where(s => Distance(s.Monster.Walk.Position(now), stormAt) > 10)
                        .Select(s => Distance(cand, s.Monster.Walk.Position(now)))
                        .DefaultIfEmpty(90).Min();
                    double score = Math.Min(nearestOther, 75) * 2.2 + fromStorm * 0.6 - fromCentre * 0.6 - Math.Abs(offset) * 8;
                    if (score > bestScore) { bestScore = score; best = cand; }
                }
            }
            return best;
        }
        public Fight(Player c)
        {
            scene = SceneOf(c);
            area = c.Area;
            outsideAscentUsed = c.Instance.HasState(Flag("OutsideAscent"));
            foreach (var (key, m) in c.Area.Monsters)
            {
                if (m.Variety?.Id == Body) { id = key; body = m; }
                if (m.Variety?.Id == Throne) throne = key;
                if (m.Variety?.Id is Apparition or Detached) apparition = key;
                if (m.Variety?.Id == ApparitionDaemon) apparitionDaemon = key;
            }
            if (body?.LifePhases is { } phases)
                for (int n = phases.Completed + 1; n <= 3 && c.Instance.HasState(Flag("Phase" + n)); n++)
                { phases.Begin((uint)((ulong)body.MaxLife * (uint)phases.NextPercent / 100), body.MaxLife); phases.Finish(); }
            stage = c.Instance.HasState(Flag("Won")) ? 8
                : body?.Dead == true ? 7
                : body?.LifePhases?.Active == true || c.Instance.HasState(Flag("Intermission")) ? 6
                : c.Instance.HasState(Flag("Started")) ? 4 : c.Instance.HasState(Flag("IntroDone")) ? 2 : 0;
            envStage = c.Instance.HasState(Flag("Env5")) || stage == 8 ? 5
                : c.Instance.HasState(Flag("Env4")) || Round >= 3 ? 4
                : c.Instance.HasState(Flag("Env3")) || Round >= 2 ? 3
                : c.Instance.HasState(Flag("Env2")) || Round >= 1 ? 2
                : c.Instance.HasState(Flag("Env1")) || stage >= 1 ? 1 : 0;
            zanaPostFightSpawned = c.Instance.HasState(Flag("ZanaPostFight"));
            zanaEmergeStage = stage == 8 ? 2 : 0;
        }
        static (ushort Row, byte Slot, float Seconds)[] EnvStack(int level)
        {
            var list = new List<(ushort Row, byte Slot, float Seconds)>(5);
            if (level >= 1) list.Add((EnvIntro, 6, 0.5f));
            if (level >= 2) list.Add((EnvBurning1, 0, 0.0f));
            if (level >= 3) list.Add((EnvBurning2, 0, 0.0f));
            if (level >= 4) list.Add((EnvBurning3, 0, 0.0f));
            if (level >= 5) list.Add((EnvCompleted, 0, 0.0f));
            return [.. list];
        }
        async Task SetEnvStage(Player c, int next)
        {
            if (next <= envStage) return;
            envStage = next;
            c.Instance.SetState(Flag("Env" + next));
            await AreaEnvironments.SetMany(c, EnvKey, EnvStack(envStage), $"0x00df Sirus env stage {envStage}");
        }
        async Task EnsurePostFightZana(Player p)
        {
            if (p.Closed || p.LeavingArea) return;
            lock (p.Npcs)
            {
                if (p.Npcs.Values.Any(n => string.Equals(n.Npc.Id, ZanaPostFightNpc, StringComparison.Ordinal))) return;
            }
            if (Npcs.Find(ZanaPostFightNpc) is not { Supported: true } zanaNpc) return;
            if (zanaEmergeStage >= 2 && zanaNpc.StateMachine is { } sm)
                zanaNpc = zanaNpc with { StateMachine = sm.Set("emerge", 2).Set("visible", 1) };
            var at = p.Layout.Near((scene.Centre.X - 10, scene.Centre.Y + 10));
            try { await SpawnNpc(p, zanaNpc, at.X, at.Y, 0f); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
        }
        async Task SetPostFightZanaState(byte emerge, byte visible)
        {
            foreach (var p in Present.ToArray())
            {
                uint npcId = 0;
                SpawnedNpc? spawned = null;
                lock (p.Npcs)
                {
                    foreach (var (oid, n) in p.Npcs)
                        if (string.Equals(n.Npc.Id, ZanaPostFightNpc, StringComparison.Ordinal))
                        {
                            npcId = oid;
                            spawned = n;
                            break;
                        }
                }
                if (npcId == 0 || spawned?.Npc.Components is not { } comps || spawned.Npc.StateMachine is not { } sm)
                    continue;
                int smIdx = -1;
                for (int i = 0; i < comps.Count; i++) if (comps[i] == "StateMachine") { smIdx = i; break; }
                if (smIdx < 0) continue;
                var updated = sm.Set("emerge", emerge).Set("visible", visible);
                lock (p.Npcs)
                {
                    if (p.Npcs.TryGetValue(npcId, out var cur))
                        p.Npcs[npcId] = cur with { Npc = cur.Npc with { StateMachine = updated } };
                }
                try
                {
                    await SendWorldRecord(p, npcId, InstanceEntities.StateMachineUpdate(npcId, (byte)smIdx, updated),
                        $"0x02bc ZanaOrionPostFight emerge={emerge} visible={visible}");
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }
        async Task SpawnOriathCivilians(Player c)
        {
            if (c.Instance.HasState(Flag("Civilians"))) return;
            var points = AreaPopulation.LoadPoints(Area, c.Seed, [])
                .Where(p => p.Name.Contains("OriathCivilian", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            bool allSpawned = true;
            for (int i = 0; i < OriathCivilians.Length; i++)
            {
                if (IsStopped || c.Closed || c.LeavingArea) return;
                string civId = OriathCivilians[i];
                if (area.Monsters.Values.Any(
                    m => !m.Dead && string.Equals(m.Variety?.Id, civId, StringComparison.Ordinal)))
                    continue;
                if (Monsters.Find(civId) is not { Supported: true } civ) continue;
                (int X, int Y) at;
                if (i < points.Length)
                    at = c.Layout.Near((points[i].X, points[i].Y));
                else
                {
                    double angle = Math.Tau * i / OriathCivilians.Length + 0.35;
                    double radius = 58 + (i % 2) * 16;
                    at = c.Layout.Near((scene.Centre.X + (int)Math.Round(Math.Cos(angle) * radius),
                        scene.Centre.Y + (int)Math.Round(Math.Sin(angle) * radius)));
                }
                uint key = await SpawnMonster(c, civ, (byte)LevelFor(c), MonsterRarity.Normal,
                    at.X, at.Y, friendly: true, rotation: 0f, scripted: true,
                    owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
                if (key != 0 && c.MinionOrigins.TryRemove(key, out var origin))
                    c.Instance.World.MonsterOrigins[key] = origin;
                if (key == 0) allSpawned = false;
                if (IsStopped || c.Closed || c.LeavingArea) return;
            }
            if (allSpawned && !IsStopped && !c.Closed && !c.LeavingArea)
                c.Instance.SetState(Flag("Civilians"));
        }
        async Task EnsureApparitionDaemon(Player c, (int X, int Y) at)
        {
            if (apparitionDaemon != 0
                && c.Area.Monsters.TryGetValue(apparitionDaemon, out var existing) && !existing.Dead)
                return;
            if (Monsters.Find(ApparitionDaemon) is not { Supported: true } daemon) return;
            apparitionDaemon = await SpawnMonster(c, daemon, (byte)LevelFor(c), MonsterRarity.Unique,
                at.X, at.Y, rotation: 3 * MathF.PI / 2, scripted: true,
                owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; m.DamageImmune = true; });
        }
        public void Unbind(Player p)
        {
            if (!players.Remove(p)) return;
            bound.Remove(p);
            rulesetSent.Remove(p);
            if (introEscapeNpcs.Remove(p, out uint escapeId))
            {
                p.RemoveBlocker(escapeId);
                lock (p.Npcs) p.Npcs.Remove(escapeId);
            }
            if (cloneTarget == p) cloneTarget = null;
            foreach (var fx in visuals) DropVisual(p, fx);
            foreach (var key in carry.Keys.Where(k => k.Item1 == p).ToArray()) carry.Remove(key);
        }
        public async Task Bind(Player c)
        {
            if (IsStopped || c.Closed || c.LeavingArea) return;
            for (int i = players.Count - 1; i >= 0; i--)
                if (players[i].Closed || players[i].LeavingArea) Unbind(players[i]);
            if (!players.Contains(c))
            {
                players.Add(c);
                if (throne != 0) await SendRuleset(c, throne);
                foreach (var fx in visuals) await CreateFx(c, fx);
                if (stage == 1) await EnsureIntroEscapeNpc(c);
                if (c.Instance.HasState(Flag("ZanaPostFight"))) await EnsurePostFightZana(c);
            }
            if (body is null || bound.Contains(c) || !Awake(c, id) || SkillsFor(c, body.Variety!, body.Level) is not { } skills) return;
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = c;
            try
            {
                await SendWorldRecord(c, id, InstanceEntities.PlayerSkillsChange(id, skills, []), "[Sirus] native skills");
                bound.Add(c);
            }
            finally { Program.ViewOf.Value = previous; }
        }
        Player? Target(double now)
        {
            var centre = stage switch
            {
                0 or 1 => scene.Trigger ?? scene.Centre,
                2 => scene.Centre,
                5 or 6 when area.Monsters.TryGetValue(throne, out var seat) => seat.Walk.Position(now),
                _ => Position(now),
            };
            return Present.Where(Eligible).MinBy(p => Distance(p.Walk.Position(now), centre));
        }
        async Task All(uint actor, byte[] bytes, bool awake = false) => await All(actor, new[] { bytes }, awake);
        async Task All(uint actor, byte[][] records, bool awake = false)
        {
            await SendToAreaMembers(Present.Where(p => !awake || Awake(p, actor)).ToArray(), p =>
                SendWorldRecords(p, actor, () => records.Select(r => r.ToArray()).ToArray(), null,
                    still: () => CurrentGameWork && !IsStopped && !p.Closed && !p.LeavingArea));
        }
        Task Remove(uint actor) => SendToAreaMembers(Present.ToArray(), p => SendWorldRemoval(p, actor));
        async Task SendRuleset(Player p, uint throneId)
        {
            if (IsStopped || !CurrentGameWork || throneId == 0) return;
            var instance = p.Instance;
            bool StillPresent() => !IsStopped && CurrentGameWork && !p.Closed && !p.LeavingArea
                && !Program.OutputEnded(p) && ReferenceEquals(p.Area, area) && p.Instance == instance;
            if (!StillPresent() || rulesetSent.Contains(p)) return;
            var packet = RulesetPacket(throneId);
            var output = p.Connection.WorldOutput;
            if (p.Area.Owned && output.Started)
            {
                p.Area.Delta.Add(new(0, packet, "0x02c9 AtlasOrionFightRules",
                    WorldOrder.Last, AreaDelta.Kind.Message, Only: p));
                rulesetSent.Add(p);
                return;
            }
            try
            {
                if (p.Connection.LockstepClient && output.Started && output.Has(throneId)
                    && !await output.AwaitBirths([output.PublishedObject(throneId)]))
                    return;
                bool admitted = false;
                byte[]? Gate()
                {
                    if (!StillPresent()) return null;
                    admitted = true;
                    return packet;
                }
                await Send(p, [], "0x02c9 AtlasOrionFightRules", atGate: Gate);
                if (admitted) rulesetSent.Add(p);
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
        }
        async Task Voice(ushort line, ushort speaker = 407)
        {
            if (IsStopped || !CurrentGameWork) return;
            foreach (var p in Present.ToArray())
            {
                if (IsStopped || !CurrentGameWork) return;
                var instance = p.Instance;
                bool StillPresent() => !IsStopped && CurrentGameWork && !p.Closed && !p.LeavingArea
                    && !Program.OutputEnded(p) && ReferenceEquals(p.Area, area) && p.Instance == instance;
                if (!StillPresent()) continue;
                try
                {
                    await Send(p, InstanceNpcs.TextAudio(0, speaker, line, 0, mode: 2, interrupt: false),
                        $"[Sirus] NPCTextAudio {line}", still: StillPresent);
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }
        async Task State(Player c, uint actor, params (string Name, int Value)[] changes)
        {
            if (!c.Area.Monsters.TryGetValue(actor, out var m) || m.States is not { } states) return;
            foreach (var (name, value) in changes) states = states.Set(name, value);
            m.States = states;
            if (c.Instance.World.MonsterOrigins.TryGetValue(actor, out var origin))
                c.Instance.World.MonsterOrigins[actor] = origin with { Object = origin.Object with { StateMachine = states } };
            int component = m.Variety!.ComponentsOrBase.ToList().IndexOf("StateMachine");
            if (component >= 0) await All(actor, InstanceEntities.StateMachineUpdate(actor, (byte)component, states), true);
        }
        async Task Bar(Player c, bool show)
        {
            body!.BossBarShown = show;
            await State(c, id, ("boss_life_bar", show ? 1 : 0), ("disable_life_bar", show ? 0 : 1));
            foreach (var p in Present) { if (show) BossBars(p).Add(id); else BossBars(p).Remove(id); }
        }
        async Task Basic(Player c, uint actor, string action, double now, double duration)
        {
            if (!c.Area.Monsters.TryGetValue(actor, out var m) || Game.SkillsFor(c).ActionSkillId(action) is not { } skill) return;
            var from = m.Walk.Position(now);
            m.ActionGeneration++; m.SwingGeneration = null; m.BusyUntil = now + duration;
            await All(actor, [InstanceProtocol.ActionStarted(actor, from.X, from.Y, from.X, from.Y, skill, c.NextActionSequence(), 0x0408),
                InstanceProtocol.ActionEnded(actor)], true);
        }
        async Task Teleport(Player c, uint actor, (int X, int Y) at, double now)
        {
            if (!c.Area.Monsters.TryGetValue(actor, out var m)) return;
            m.Walk.Teleport(at.X, at.Y, now);
            await All(actor, InstanceProtocol.Teleport(actor, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ), true);
        }
        async Task<uint> Actor(Player c, string type, (int X, int Y) at, bool rewards = false)
        {
            if (Monsters.Find(type) is not { Supported: true } v || v.Id != type) throw new InvalidOperationException("Unsupported Sirus actor: " + type);
            return await SpawnMonster(c, v, (byte)LevelFor(c), MonsterRarity.Unique, at.X, at.Y,
                rotation: 3 * MathF.PI / 2, scripted: true, owned: (_, m) => { m.NoRewards = !rewards; m.EntranceGrace = true; });
        }
        async Task Initialize(Player c, double now)
        {
            if (envStage > 0)
            {
                AreaEnvironments.EnsureState(c, EnvKey, EnvStack(envStage));
                await AreaEnvironments.Sync(c, "0x00df Sirus env sync");
            }
            if (stage == 8)
            {
                foreach (var p in Present.ToArray()) await EnsurePostFightZana(p);
                initialized = true;
                return;
            }
            if (throne == 0) throne = await Actor(c, Throne, scene.Centre);
            if (throne != 0)
                foreach (var p in Present.ToArray())
                    await SendRuleset(p, throne);
            if (apparition == 0 && Round < 3 && body?.Dead != true) apparition = await Actor(c, Apparition, scene.Centre);
            if (body is null)
            {
                id = await Actor(c, Body, scene.Centre, rewards: true);
                body = c.Area.Monsters[id]; body.LifePhases ??= Phases(body.Variety!);
                await Teleport(c, id, scene.Centre, now);
            }
            body.LifePhases ??= Phases(body.Variety!);
            if (body.LifePhases is { } gate) gate.DamageTakenPercent = BaselineDamage(c, body);
            foreach (var (key, m) in c.Area.Monsters)
                if (m.Variety?.Id is Storm or StationaryStorm) { m.EntranceGrace = true; m.NoRewards = true; RegisterStorm(key, m, now); }
            if (stage == 4)
            {
                CampaignBossHelpers.SetInvulnerable(c, id, body, false);
                body.EntranceGrace = false;
                ringAt = ThronePosition(c, now);
                await State(c, id, ("norendering", 0), ("throne", 0));
                await State(c, throne, ("human", 0), ("visible", 0), ("point_light", 0));
                await Bar(c, true);
                if (Round == 3 && !body.Dead) await EnsureApparitionDaemon(c, ringAt);
                ready = now + 1;
                nextApparition = now + 7;
            }
            if (stage == 6)
            {
                body.EntranceGrace = true;
                CampaignBossHelpers.SetInvulnerable(c, id, body, true);
                await State(c, throne, ("human", 1), ("visible", 1), ("point_light", 1));
            }
            if (stage == 0 && Distance(c.Walk.Position(now), scene.Centre) < 220)
            {
                await SetEnvStage(c, 1);
                c.Instance.SetState(Flag("IntroDone")); stage = 2;
                foreach (var p in Present.ToArray()) await UpdateShownTransitions(p, "Sirus already in Oriath");
            }
            if (!c.Instance.HasState(Flag("Storms")))
            {
                foreach (var point in AreaPopulation.LoadPoints(Area, c.Seed, []).Where(p => p.Name == StationaryStorm))
                {
                    uint key = await Actor(c, StationaryStorm, (point.X, point.Y));
                    RegisterStorm(key, c.Area.Monsters[key], now);
                }
                c.Instance.SetState(Flag("Storms"));
            }
            await SpawnOriathCivilians(c);
            initialized = true;
        }
        public async Task Step(Player c, double now)
        {
            if (IsStopped || !CurrentGameWork || c.Paused) return;
            if (!initialized) await Initialize(c, now);
            if (zanaEmergeStage == 1 && now >= deathAt + 14.45)
            {
                zanaEmergeStage = 2;
                await SetPostFightZanaState(2, 1);
            }
            if (stage == 8) return;
            if (kiracWoundedAt > 0 && now >= kiracWoundedAt && !c.Instance.HasState(Flag("KiracWounded")))
            {
                c.Instance.SetState(Flag("KiracWounded"));
                kiracWoundedAt = 0;
                await Voice(5713, 410);
            }
            if (body!.Dead || body.Life == 0)
            {
                if (stage != 7)
                {
                    CancelCombat(); stage = 7; deathAt = now; hazardsCleared = false; deadline = now + 12.43;
                    await ClearWalls(c);
                    await Bar(c, false); await Voice(5698);
                    await State(c, throne, ("human", 0), ("visible", 0), ("point_light", 0));
                    await Retire(c, apparition); apparition = 0;
                    if (apparitionDaemon != 0) { await Retire(c, apparitionDaemon); apparitionDaemon = 0; }
                    await SetEnvStage(c, 5);
                    foreach (var p in Present.ToArray()) await RemoveExposure(p);
                    Console.WriteLine("[Sirus] defeated; native death sequence");
                }
                if (!hazardsCleared && now >= deathAt + 6.5) { hazardsCleared = true; await ClearHazards(); }
                if (!zanaPostFightSpawned && now >= deathAt + 9.43)
                {
                    zanaPostFightSpawned = true;
                    c.Instance.SetState(Flag("ZanaPostFight"));
                    foreach (var p in Present.ToArray()) await EnsurePostFightZana(p);
                }
                if (now >= deadline)
                {
                    c.Instance.SetState(Flag("ExitPortal"));
                    c.Instance.SetState(Flag("Won"));
                    stage = 8;
                    if (!hazardsCleared) { hazardsCleared = true; await ClearHazards(); }
                    if (zanaPostFightSpawned && zanaEmergeStage == 0)
                    {
                        zanaEmergeStage = 1;
                        await SetPostFightZanaState(1, 1);
                    }
                    foreach (var p in Present.ToArray())
                        await UpdateShownTransitions(p, "Sirus Oriath Docks escape portal");
                }
                return;
            }
            if (stage == 4 && body.LifePhases!.Begin(body.Life, body.MaxLife)) await Ascend(c, now);
            await Maintenance(c, now);
            var target = Target(now);
            if (target is null || stage >= 3 && Distance(target.Walk.Position(now), scene.Centre) >= 220)
            {
                outsideSince = 0;
                return;
            }
            var player = target.Walk.Position(now);
            if (stage is 0 or 1) { await Intro(c, target, now); return; }
            if (stage == 2)
            {
                if (Distance(player, scene.Centre) > 60) return;
                c.Instance.SetState(Flag("Started"));
                await Voice(5684); await Descend(c, now); return;
            }
            if (stage == 3 && now >= deadline)
            {
                if (body.LifePhases!.Active)
                {
                    body.LifePhases.Finish();
                    c.Instance.SetState(Flag("Phase" + Round));
                    if (Round == 3)
                    {
                        body.Life = (uint)((ulong)body.MaxLife * 75 / 100);
                        await State(c, id, ("apparition_merged", 1));
                        await Retire(c, apparition); apparition = 0;
                        await State(c, throne, ("visible", 0));
                        await EnsureApparitionDaemon(c, ringAt == default ? scene.Centre : ringAt);
                        await SetEnvStage(c, 4);
                    }
                }
                c.Instance.ClearState(Flag("Intermission"));
                await KeepRing(c, now);
                body.EntranceGrace = false; stage = 4; ready = now + .8; nextApparition = now + 7;
                await Bar(c, true); Console.WriteLine($"[Sirus] phase {Round + 1}, life {body.Life}/{body.MaxLife}, ring at {ringAt}");
            }
            if (stage == 4)
            {
                // The safe zone is the fixed ring (`ringAt`, radius 70) anchored when Sirus descended for this phase.
                // Leaving it before the final awakened phase (`Round < 3`) forces one extra intermission without
                // advancing `Round`, up to once per fight (3 normal health transitions + 1 out-of-ring = max 4).
                var safeCentre = ringAt == default ? scene.Centre : ringAt;
                if (Round < 3 && !outsideAscentUsed && !Present.Any(p => Eligible(p) && Distance(p.Walk.Position(now), safeCentre) <= 70))
                    outsideSince = outsideSince == 0 ? now : outsideSince;
                else outsideSince = 0;
                if (outsideSince != 0 && now - outsideSince > 3 && Round < 3 && !outsideAscentUsed)
                {
                    outsideSince = 0; outsideAscentUsed = true; c.Instance.SetState(Flag("OutsideAscent"));
                    Console.WriteLine($"[Sirus] player left safe ring {safeCentre}; extra intermission triggered");
                    await Ascend(c, now); return;
                }
                if (Distance(player, Position(now)) > 140) return;
                await Combat(target, now);
                if (Round < 3 && special == 0 && now >= nextApparition) { await ApparitionAttack(target, now); nextApparition = now + 9; }
            }
            if (stage == 5)
            {
                var thronePos = ThronePosition(c, now);
                body.Walk.Teleport(thronePos.X, thronePos.Y, now);
                // Once `Emerge2` (`throne_activate_01`) has seated him on the throne, hide the ground body and glide
                // the throne out of the expanding storm toward `throneGoal` at `ThroneDriftCellsPerSecond` (~15 s for
                // 52 cells) instead of letting `AtlasExile5Throne.act`'s `movement_speed 435` sprint there in 1 s.
                if (now >= throneAscendAt + 2.0)
                {
                    if (!throneMoving)
                    {
                        throneMoving = true; throneStepAt = now;
                        await State(c, id, ("norendering", 1));
                    }
                    if (now >= throneStepAt)
                    {
                        throneStepAt = now + 0.35;
                        double total = Math.Max(1, Distance(throneDriftFrom, throneGoal));
                        double frac = Math.Clamp((now - (throneAscendAt + 2.0)) * ThroneDriftCellsPerSecond / total, 0, 1);
                        var stepTo = (
                            X: throneDriftFrom.X + (int)Math.Round((throneGoal.X - throneDriftFrom.X) * frac),
                            Y: throneDriftFrom.Y + (int)Math.Round((throneGoal.Y - throneDriftFrom.Y) * frac));
                        await MoveThrone(c, stepTo, now);
                        // Keep the projection hovering with the drifting throne during intermission.
                        if (apparition != 0) await Teleport(c, apparition, stepTo, now);
                    }
                }
                // The apparition keeps casting through the whole intermission while he rides the throne.
                if (Round < 3 && now >= nextApparition) { await ApparitionAttack(target, now); nextApparition = now + 9; }
                // Only allow dismounting once the storm has finished forming and the throne has drifted clear of its
                // core, so standing next to him when the transition starts cannot skip the throne phase.
                bool stormCleared = now >= throneAscendAt + StormFormSeconds + 2.0
                    && (Distance(thronePos, throneDriftFrom) >= 40 || now >= throneAscendAt + 15);
                if (stormCleared && Distance(player, thronePos) < ThroneDismountCells)
                {
                    stage = 6; deadline = now;
                }
            }
            if (stage == 6 && Distance(player, ThronePosition(c, now)) < 48) await Descend(c, now);
        }
        async Task Descend(Player c, double now)
        {
            bool final = body!.LifePhases is { Active: true, Completed: 2 };
            var landed = c.Layout.Near(ThronePosition(c, now));
            if (stage == 6)
            {
                CancelCombat();
                await ClearTemporary(c);
                await Retire(c, apparition);
                apparition = final ? 0 : await Actor(c, Apparition, landed);
            }
            ringAt = landed;
            await Teleport(c, throne, landed, now);
            await Teleport(c, id, landed, now);
            if (!final) await PlaceRing(c, landed, now);
            else await RemoveRing(c);
            CampaignBossHelpers.SetInvulnerable(c, id, body, false);
            body.EntranceGrace = true; stage = 3; deadline = now + (final ? 4 : 2);
            await State(c, id, ("norendering", 0), ("throne", 0), ("rocks", 1), ("cloak", final ? 0 : 1), ("eyes", 1), ("point_light", 1));
            // Hide both the seated dummy (`human = 0`) and the floating chair itself (`visible = 0`, `point_light = 0`)
            // while Sirus fights on the ground; `Ascend` restores `("human", 1), ("visible", 1), ("point_light", 1)`.
            await State(c, throne, ("human", 0), ("visible", 0), ("point_light", 0));
            await Basic(c, id, final ? "ChangeToStance2" : "Emerge", now, final ? 4 : 2);
            await Basic(c, throne, "Emerge", now, 2);
            if (body.LifePhases is { Active: true } active)
                await Voice(final ? (ushort)5696 : active.Completed == 0 ? (ushort)5685 : (ushort)5692);
            await PushStormsOut(c, landed, 82);
        }
        async Task Ascend(Player c, double now)
        {
            CancelCombat(); outsideSince = 0; body!.LifePhases!.DamageTakenPercent = BaselineDamage(c, body);
            c.Instance.SetState(Flag("Intermission"));
            var at = ringAt == default ? Position(now) : ringAt;
            stage = 5; throneDriftFrom = at; throneAscendAt = now; throneMoving = false;
            throneGoal = PickThroneGoal(c, at, now);
            deadline = now + StormFormSeconds + 2;
            CampaignBossHelpers.SetInvulnerable(c, id, body, true);
            await Bar(c, false); await RemoveRing(c); await ClearTemporary(c);
            await Teleport(c, throne, at, now);
            await Teleport(c, id, at, now);
            await Retire(c, apparition);
            apparition = await Actor(c, Detached, at);
            nextApparition = now + 4;
            await State(c, id, ("throne", 1)); await State(c, throne, ("human", 1), ("visible", 1), ("point_light", 1));
            await Basic(c, id, "Emerge2", now, 8); await Basic(c, throne, "Emerge2", now, 8);
            await Voice(5659);
            if (body.LifePhases.Active)
                await SetEnvStage(c, Round == 0 ? 2 : Round == 1 ? 3 : 4);
            for (int wave = 0; wave < 8; wave++)
            {
                double when = now + 1.2 + wave;
                float grow = 2.5f + wave * 2.2f;
                FxAt(at, Art + "deathzoneshock.ao", when, 1.6, clip: 0, scale: grow);
            }
            Schedule(now + 1.1, async live =>
            {
                if (stage is not (5 or 6)) return;
                uint storm = await Actor(live, Storm, at);
                if (live.Area.Monsters.TryGetValue(storm, out var formed))
                    RegisterStorm(storm, formed, AreaTime(live), forming: true);
            });
        }
        public void Stop()
        {
            if (stopped) return;
            stopped = true;
            Volatile.Write(ref cleaned, 1);
            CancelCombat(); actionEnds.Clear(); ClearAllExposure();
            if (body is { } boss && id != 0)
            {
                uint bossId = id;
                void ClearBoss(GameArea current)
                {
                    if (boss.DamageImmune)
                        CampaignBossHelpers.ClearInvulnerableOnUnload(current, bossId, boss);
                }
                if (area.Driven && !area.Owned) area.Defer(ClearBoss);
                else ClearBoss(area);
            }
            foreach (var p in players)
                foreach (var fx in visuals)
                {
                    p.RemoveBlocker(fx.Id);
                    if (p.RemoveDoorBarrier(fx.Id)) p.UpdateBarrier();
                    if (!p.Closed && !p.LeavingArea)
                        p.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(fx.Id), null, WorldId: fx.Id, RemovesObject: true));
                }
            foreach (var (p, npcId) in introEscapeNpcs)
            {
                p.RemoveBlocker(npcId);
                lock (p.Npcs) p.Npcs.Remove(npcId);
                if (!p.Closed && !p.LeavingArea)
                    p.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(npcId), null,
                        WorldId: npcId, RemovesObject: true));
            }
            visuals.Clear(); patches.Clear(); quads.Clear(); carry.Clear();
            bound.Clear(); rulesetSent.Clear(); introEscapeNpcs.Clear(); players.Clear();
        }
        void ClearAllExposure()
        {
            foreach (var p in players) ClearExposure(p);
        }
    }
}
