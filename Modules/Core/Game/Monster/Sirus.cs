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
        finally { f.Gate.Release(); }
    }
    internal static async Task Leaving(Player c)
    {
        if (c.Layout.Id != Area) return;
        if (Fights.TryGetValue(c.Instance, out var fight))
        {
            await fight.Gate.WaitAsync();
            try { fight.Unbind(c); }
            finally { fight.Gate.Release(); }
        }
        await RemoveExposure(c);
    }
    internal static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var f in Fights) f.Value.Stop();
            foreach (var e in Exposures) ClearExposure(e.Key);
        }
    }
    internal sealed partial class Fight
    {
        internal readonly SemaphoreSlim Gate = new(1);
        readonly List<Player> players = [];
        readonly HashSet<Player> bound = [];
        readonly Scene scene;
        readonly GameArea area;
        SpawnedMonster? body;
        uint id, throne, apparition;
        bool initialized, stopped;
        int stage, introBeat, rotation;
        double deadline, ready, nextApparition, introAt, outsideSince, stormPulseAt;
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
            }
            if (body?.LifePhases is { } phases)
                for (int n = phases.Completed + 1; n <= 3 && c.Instance.HasState(Flag("Phase" + n)); n++)
                { phases.Begin((uint)((ulong)body.MaxLife * (uint)phases.NextPercent / 100), body.MaxLife); phases.Finish(); }
            stage = c.Instance.HasState(Flag("Won")) ? 8
                : body?.Dead == true ? 7
                : body?.LifePhases?.Active == true || c.Instance.HasState(Flag("Intermission")) ? 6
                : c.Instance.HasState(Flag("Started")) ? 4 : c.Instance.HasState(Flag("IntroDone")) ? 2 : 0;
        }
        public void Unbind(Player p)
        {
            if (!players.Remove(p)) return;
            bound.Remove(p);
            if (cloneTarget == p) cloneTarget = null;
            foreach (var fx in visuals) DropVisual(p, fx);
            foreach (var key in carry.Keys.Where(k => k.Item1 == p).ToArray()) carry.Remove(key);
        }
        public async Task Bind(Player c)
        {
            if (stopped || c.Closed || c.LeavingArea) return;
            for (int i = players.Count - 1; i >= 0; i--)
                if (players[i].Closed || players[i].LeavingArea) Unbind(players[i]);
            if (!players.Contains(c))
            {
                players.Add(c);
                foreach (var fx in visuals) await CreateFx(c, fx);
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
                    still: () => CurrentGameWork && !stopped && !p.Closed && !p.LeavingArea));
        }
        Task Remove(uint actor) => SendToAreaMembers(Present.ToArray(), p => SendWorldRemoval(p, actor));
        async Task Voice(ushort line, ushort speaker = 407)
        {
            foreach (var p in Present.ToArray()) { await Send(p, InstanceNpcs.TextAudio(0, speaker, line), $"[Sirus] NPCTextAudio {line}"); }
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
            if (stage == 8) { initialized = true; return; }
            if (throne == 0) throne = await Actor(c, Throne, scene.Centre);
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
            initialized = true;
        }
        public async Task Step(Player c, double now)
        {
            if (stopped || !CurrentGameWork || c.Paused) return;
            if (!initialized) await Initialize(c, now);
            if (stage == 8) return;
            if (body!.Dead || body.Life == 0)
            {
                if (stage != 7)
                {
                    CancelCombat(); stage = 7; deadline = now + 6.5;
                    await ClearWalls(c);
                    await Bar(c, false); await Voice(5698); await State(c, throne, ("human", 0), ("visible", 0), ("point_light", 0));
                    await Retire(c, apparition); apparition = 0;
                    foreach (var p in Present.ToArray()) await RemoveExposure(p);
                    Console.WriteLine("[Sirus] defeated; native death sequence");
                }
                if (now >= deadline) { c.Instance.SetState(Flag("Won")); stage = 8; await ClearHazards(); }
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
            if (Round > 0 || final) await Voice(final ? (ushort)5696 : Round == 0 ? (ushort)5692 : (ushort)5694);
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
            await Voice((ushort)(5681 + Math.Min(2, Round)));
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
            stopped = true; CancelCombat(); actionEnds.Clear(); ClearAllExposure();
            if (body is not null && body.DamageImmune)
                CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, body);
            foreach (var p in players)
                foreach (var fx in visuals)
                {
                    p.RemoveBlocker(fx.Id);
                    bool barRemoved = p.DoorBarriers.Remove(fx.Id);
                    bool sightRemoved = p.SightDoorBarriers.Remove(fx.Id);
                    if (barRemoved || sightRemoved) p.UpdateBarrier();
                    if (!p.Closed && !p.LeavingArea)
                        p.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(fx.Id), null, WorldId: fx.Id, RemovesObject: true));
                }
            visuals.Clear(); patches.Clear(); quads.Clear(); carry.Clear(); bound.Clear(); players.Clear();
        }
        void ClearAllExposure()
        {
            foreach (var p in players) ClearExposure(p);
        }
    }
}
