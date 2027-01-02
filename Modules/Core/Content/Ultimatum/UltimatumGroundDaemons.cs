using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    public sealed record Daemon(uint Id, ushort Hash, double Next, double Until = double.MaxValue, bool Started = false);
    sealed class GroundRecipient
    {
        public readonly ArenaHazards.Exposure Exposure = new();
        public readonly object Slow = new(), Recovery = new();
        public ushort SlowRow, RecoveryRow;
    }
    readonly Dictionary<Player, GroundRecipient> groundRecipients = [];
    sealed record DaemonArea(double Radius, double Physical, double Chaos, int MinionDamagePct);
    readonly Dictionary<(ushort Hash, byte Level), DaemonArea[]> daemonAreas = [];
    DaemonArea[] DaemonAreas(Player p, ushort hash, UltimatumTables.DaemonConfig config, byte level)
    {
        if (daemonAreas.TryGetValue((hash, level), out var areas)) return areas;
        areas = (config.Variety.GrantedEffects ?? []).Select(effect =>
        {
            var native = GolemData.Skill(SkillsFor(p), effect, level).Stats;
            int Get(uint key) => native.GetValueOrDefault(key);
            double basis = config.Kind == UltimatumTables.DaemonKind.Sand ? Math.Ceiling(GroundKindOf("Quicksand")?.ArtCells ?? 12) : 18;
            return new DaemonArea(SkillArea.Radius((int)basis, Get, true), Get(Stat.BasePhysicalDamageToDealPerMinute) / 60d,
                Get(Stat.BaseChaosDamageToDealPerMinute) / 60d, Get(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions));
        }).ToArray();
        return daemonAreas[(hash, level)] = areas;
    }

    async Task BuildDaemons(Player p, Live live, Random rng)
    {
        lock (live.Checkpoint)
        {
            live.Daemons.Clear();
            live.DaemonNext.Clear();
        }
        foreach (ushort hash in live.Run.Active)
        {
            if (UltimatumTables.Daemon(hash) is not { } config) continue;
            for (int i = 0; i < config.Count; i++)
            {
                var at = config.Kind == UltimatumTables.DaemonKind.BloodRing ? (live.X, live.Y)
                    : p.Layout.Near((live.X + rng.Next(-25, 26), live.Y + rng.Next(-25, 26)));
                await SpawnDaemon(p, live, config, hash, at, AreaTime(p));
            }
            if (DaemonInterval(p, config, live.Level) is > 0 and var interval) live.DaemonNext[hash] = AreaTime(p) + interval;
        }
    }

    async Task SpawnDaemon(Player p, Live live, UltimatumTables.DaemonConfig config, ushort hash, (int X, int Y) at, double now)
    {
        if (config.Kind == UltimatumTables.DaemonKind.Revenant)
        { await SpawnStalker(p, live, config, hash, at, now); return; }
        var skills = (config.Variety.GrantedEffects ?? []).Select((effect, i) => new MonsterKitSkill(effect,
            BossKits.AttackFor(p, config.Variety, live.Level, effect, (ushort)(0x4000 + i)) with
            { NoContact = true, Damage = DamagePacket.Empty, Effect = effect }, 0)).ToArray();
        uint id = await SpawnMonster(p, config.Variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
            extraKit: skills, instanceOwned: true, scripted: true, nonBlocking: true,
            owned: (admitted, body) =>
            {
                live.Members.TryAdd(admitted, 0); body.NoRewards = true; body.DamageImmune = true;
                body.Attack = skills.FirstOrDefault()?.Attack;
            });
        if (id == 0) throw new InvalidDataException($"Ultimatum daemon {config.Variety.Id} could not be spawned");
        double until = config.Kind switch
        {
            UltimatumTables.DaemonKind.Sand => now + GolemData.Skill(SkillsFor(p), config.Variety.GrantedEffects![0], live.Level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d,
            UltimatumTables.DaemonKind.Saw => now + 8,
            UltimatumTables.DaemonKind.Frost => now + 20,
            _ => double.MaxValue,
        };
        lock (live.Checkpoint)
        {
            live.Members.TryAdd(id, 0); live.Daemons.Add(new(id, hash, now + config.Interval, until));
        }
        Keep(p, live, defer: true);
        if (config.Kind == UltimatumTables.DaemonKind.Graveyard)
            p.Area.Buffs.Set(id, new(BuffRows.Find(config.Rank >= 3 ? "ultimatum_daemon_summon_phantasm_aura_ruin"
                : "ultimatum_daemon_summon_phantasm_aura"), id));
    }

    async Task TickDaemons(Player p, Live live, double now)
    {
        if (now < live.NextDaemonEffects) return;
        live.NextDaemonEffects = now + .1;
        foreach (var blood in live.BladeBlood.Where(b => now >= b.Until).ToArray())
        { lock (live.Checkpoint) live.BladeBlood.Remove(blood); await SendWorldRemoval(p, blood.Art, "Ultimatum blade blood expired"); }
        foreach (var (hash, next) in live.DaemonNext.ToArray())
            if (now >= next && UltimatumTables.Daemon(hash) is { } config)
            {
                lock (live.Checkpoint) live.DaemonNext[hash] = now + DaemonInterval(p, config, live.Level);
                foreach (var peer in Challengers(p, live).Where(peer => peer.PlayerLife > 0).Take(1))
                    for (int n = 0; n < config.Count; n++)
                    {
                        var target = peer.Walk.Position(now);
                        double angle = (now + n) * 2.399963229728653;
                        var at = config.Kind == UltimatumTables.DaemonKind.Sand ? target : p.Layout.Near(
                            (target.X + (int)(20 * Math.Cos(angle)), target.Y + (int)(20 * Math.Sin(angle))));
                        await SpawnDaemon(p, live, config, hash, at, now);
                    }
            }
        await TickDaemonCasts(p, live, now);
        for (int i = live.Daemons.Count - 1; i >= 0; i--)
        {
            var daemon = live.Daemons[i];
            if (UltimatumTables.Daemon(daemon.Hash) is not { } config || !p.Area.Monsters.TryGetValue(daemon.Id, out var body)) continue;
            if (config.Kind == UltimatumTables.DaemonKind.Revenant) continue;
            if (now >= daemon.Until)
            {
                body.Dead = true; body.Life = 0; body.ActionGeneration++;
                p.Area.Monsters.Remove(daemon.Id); p.Instance.World.MonsterOrigins.TryRemove(daemon.Id, out _);
                lock (live.Checkpoint) live.Daemons.RemoveAt(i);
                p.Area.MonstersVersion++;
                await SendWorldRemoval(p, daemon.Id, "Ultimatum ground expired");
                continue;
            }
            if (config.Kind is UltimatumTables.DaemonKind.Frost or UltimatumTables.DaemonKind.Flame or UltimatumTables.DaemonKind.Saw)
            { await TickTriggeredDaemon(p, live, i, daemon, config, body, now); continue; }
            if (!daemon.Started)
            {
                if (body.Kit.Count > 0)
                {
                    int generation = ++body.ActionGeneration;
                    _ = MonsterSwing(p, daemon.Id, body, generation, use: body.Kit[0].Attack);
                }
                lock (live.Checkpoint) live.Daemons[i] = daemon = daemon with { Started = true };
            }
            if (config.Kind == UltimatumTables.DaemonKind.Cloud && now >= daemon.Next)
            {
                var target = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
                    .MinBy(peer => Distance(body.Walk.Position(now), peer.Walk.Position(now)));
                if (target is not null)
                {
                    var here = body.Walk.Position(now); var aim = target.Walk.Position(now);
                    double distance = Distance(here, aim);
                    if (distance >= 3)
                    {
                        body.Walk.SetSpeed(config.Variety.MovementSpeed, now);
                        body.Walk.Order(aim.X, aim.Y, now);
                        await SendWorldRecord(p, daemon.Id, InstanceProtocol.ActionStarted(daemon.Id, here.X, here.Y, aim.X, aim.Y,
                            0x2909, body.NextSequence(), p.MonsterOrderFlags), "Ultimatum cloud follows challenger");
                    }
                }
                lock (live.Checkpoint) live.Daemons[i] = daemon with { Next = now + .5 };
            }
        }
        double damageFactor = ModifierDamageFactor(p);
        foreach (var peer in Clients(p))
        {
            if (!groundRecipients.TryGetValue(peer, out var recipient)) groundRecipients[peer] = recipient = new();
            bool active = Active(peer, live);
            var at = peer.Walk.Position(now);
            var affecting = active ? live.Daemons.Where(d => now < d.Until && p.Area.Monsters.ContainsKey(d.Id))
                .Select(d => (State: d, Config: UltimatumTables.Daemon(d.Hash)!, Body: p.Area.Monsters[d.Id])).ToArray() : [];
            DamagePacket Dot((int X, int Y) position, bool minion)
            {
                double physical = 0, chaos = 0;
                if (active) lock (live.Checkpoint) physical = SawBlades.BloodAt(live.BladeBlood, position);
                foreach (var (state, config, body) in affecting)
                {
                    if (config.Kind is not (UltimatumTables.DaemonKind.Cloud or UltimatumTables.DaemonKind.BloodRing or UltimatumTables.DaemonKind.Sand)) continue;
                    double distance = Distance(position, body.Walk.Position(now));
                    foreach (var area in DaemonAreas(p, state.Hash, config, live.Level))
                    {
                        // InvisibleFire's unexported base reach is calibrated; the native skill scales each inner/outer zone.
                        if (distance > area.Radius || config.Kind == UltimatumTables.DaemonKind.BloodRing && distance < 12) continue;
                        double factor = minion ? Math.Max(0, 1 + (area.MinionDamagePct
                            + body.Effects[Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions]) / 100d) : 1;
                        if (MonsterDamageSuppressed(body, now)) factor = 0;
                        physical = Math.Max(physical, area.Physical * factor);
                        chaos = Math.Max(chaos, area.Chaos * factor);
                    }
                }
                physical *= damageFactor;
                chaos *= damageFactor;
                return DamagePacket.Of(DamageType.Physical, physical, physical).Add(DamageType.Chaos, new(chaos, chaos));
            }
            await ArenaHazards.Ground(peer, recipient.Exposure, now, Dot,
                () => !stopped && active && live.Run.Current == UltimatumRun.Stage.Fighting);
            var sand = affecting.Where(d => d.Config.Kind == UltimatumTables.DaemonKind.Sand
                && Distance(at, d.Body.Walk.Position(now)) <= DaemonAreas(p, d.State.Hash, d.Config, live.Level)[0].Radius)
                .OrderByDescending(d => d.Config.Rank).FirstOrDefault();
            var cloud = affecting.FirstOrDefault(d => d.Config.Kind == UltimatumTables.DaemonKind.Cloud && d.Config.Rank == 4
                && Distance(at, d.Body.Walk.Position(now)) <= 28);
            var graveyard = affecting.Where(d => d.Config.Kind == UltimatumTables.DaemonKind.Graveyard
                && Distance(at, d.Body.Walk.Position(now)) <= GraveyardRadius).OrderByDescending(d => d.Config.Rank).FirstOrDefault();
            if (sand.Config is not null || cloud.Config is not null || graveyard.Config is not null)
            {
                ushort slowRow = sand.Config is not null ? BuffRows.Find("quicksand_display_buff") : BuffRows.Find("hinder");
                if (recipient.SlowRow != 0 && recipient.SlowRow != slowRow) await ReleasePlayerDebuff(peer, recipient.Slow);
                recipient.SlowRow = slowRow;
                await HoldPlayerDebuff(peer, recipient.Slow, slowRow,
                    sand.Config is not null ? sand.State.Id : cloud.Config is not null ? cloud.State.Id : graveyard.State.Id,
                    new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = sand.Config is not null ? -38 : -30 });
            }
            else { recipient.SlowRow = 0; await ReleasePlayerDebuff(peer, recipient.Slow); }
            if (graveyard.Config is { Rank: 4, TrialGraveyard: false })
            {
                ushort recoveryRow = BuffRows.Find("ultimatum_no_recovery_aura");
                if (recipient.RecoveryRow != 0 && recipient.RecoveryRow != recoveryRow) await ReleasePlayerDebuff(peer, recipient.Recovery);
                recipient.RecoveryRow = recoveryRow;
                await HoldPlayerDebuff(peer, recipient.Recovery, recoveryRow, graveyard.State.Id,
                    new Dictionary<uint, int> { [Stat.CannotRecoverLife] = 1, [Stat.CannotRecoverEnergyShield] = 1 });
            }
            else if (sand.Config?.Rank == 4)
            {
                ushort recoveryRow = BuffRows.Find("quicksand_aura");
                if (recipient.RecoveryRow != 0 && recipient.RecoveryRow != recoveryRow) await ReleasePlayerDebuff(peer, recipient.Recovery);
                recipient.RecoveryRow = recoveryRow;
                await HoldPlayerDebuff(peer, recipient.Recovery, recoveryRow, sand.State.Id,
                    new Dictionary<uint, int> { [Stat.LifeRecoveryRatePlusPct] = -50 });
            }
            else { recipient.RecoveryRow = 0; await ReleasePlayerDebuff(peer, recipient.Recovery); }
            foreach (var minion in Minions(peer))
            {
                var minionAt = minion.Monster.Walk.Position(now);
                var pit = affecting.Where(d => d.Config.Kind == UltimatumTables.DaemonKind.Sand
                    && Distance(minionAt, d.Body.Walk.Position(now)) <= DaemonAreas(p, d.State.Hash, d.Config, live.Level)[0].Radius)
                    .OrderByDescending(d => d.Config.Rank).FirstOrDefault();
                var grave = affecting.Where(d => d.Config.Kind == UltimatumTables.DaemonKind.Graveyard
                    && Distance(minionAt, d.Body.Walk.Position(now)) <= GraveyardRadius).OrderByDescending(d => d.Config.Rank).FirstOrDefault();
                if (pit.Config is not null)
                {
                    var slow = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -38 };
                    if (pit.Config.Rank == 4) slow[Stat.LifeRecoveryRatePlusPct] = -50;
                    AddMinionStatBuff(peer, minion, recipient.Slow, BuffRows.Find("quicksand_display_buff"), pit.State.Id, slow, .2);
                }
                if (grave.Config is not null)
                {
                    AddMinionStatBuff(peer, minion, recipient.Slow, BuffRows.Find("hinder"), grave.State.Id,
                        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -30 }, .2);
                    if (grave.Config.Rank == 4)
                        AddMinionStatBuff(peer, minion, recipient.Slow, BuffRows.Find("ultimatum_no_recovery_aura"), grave.State.Id,
                            new Dictionary<uint, int> { [Stat.CannotRecoverLife] = 1, [Stat.CannotRecoverEnergyShield] = 1 }, .2);
                }
            }
        }
    }

    void ClearDaemonEffects(Player p)
    {
        foreach (var peer in Clients(p)) _ = ClearGroundRecipient(peer);
    }

    async Task ClearGroundRecipient(Player p)
    {
        if (!groundRecipients.Remove(p, out var effects)) return;
        await ReleasePlayerDebuff(p, effects.Slow); await ReleasePlayerDebuff(p, effects.Recovery);
        foreach (var minion in Minions(p)) RemoveMinionStatBuffs(p, minion, effects.Slow);
    }
}
