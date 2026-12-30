using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    public sealed record Rune(uint Id, double Next, bool Casting = false, double? ChargeStarted = null)
    {
        public Rune Charge(double now, bool occupied, double seconds, out bool ready)
        {
            ready = !Casting && occupied && ChargeStarted is double start && now - start >= seconds;
            return Casting ? this : this with { ChargeStarted = occupied ? ChargeStarted ?? now : null };
        }
    }

    static readonly string[] UltimatumRuinDamageInputs = ["damage", "more_pct"];

    // Ruinous Wager names both monsters and modifiers. Scripted hazards bypass
    // the wave's MonsterModEffects, including the runes' individual storm hits.
    static double ModifierDamageFactor(Player p)
    {
        if (p.Instance is null) return 1;
        int morePct = Stats(p).GetValueOrDefault(Stat.MapUltimatumMonsterDamagePlusPctFinal);
        double code = Math.Max(0, 1 + morePct / 100d);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave13_ultimatum_ruin_damage", code,
                UltimatumRuinDamageInputs, [1.0, morePct], Program.LeagueFor(p)));
    }

    static MonsterAttack ModifierAttack(Player p, MonsterAttack attack)
    {
        double factor = ModifierDamageFactor(p);
        return factor == 1 ? attack : attack with { Damage = attack.Damage.Scale(factor) };
    }

    public static MonsterAttack RuneAttack(Player p, MonsterCatalog.Variety variety, byte level)
    {
        int effect = variety.GrantedEffects!.Single();
        var attack = BossKits.AttackFor(p, variety, level, effect, 0x4000);
        var native = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        int Get(uint key) => native.GetValueOrDefault(key);
        int duration = Get(Stat.BaseSkillEffectDuration), delay = Get(Stat.FireStormFireballDelayMs);
        if (duration <= 0 || delay <= 0 || attack.Damage.IsZero)
            throw new InvalidDataException($"Ultimatum rune {variety.Id} has invalid storm data");
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, true);
        attack = ModifierAttack(p, attack);
        return attack with { AreaAtSelf = true, Storm = new(duration, delay, radius, attack.Damage)
        {
            ImpactRadius = radius,
            FirstDamageFactor = Math.Max(0, 1 + Get(Stat.FirestormInitialImpactDamagePlusPctFinal) / 100d),
            FirstAreaFactor = Math.Sqrt(Math.Max(0, 1 + Get(Stat.FirestormInitialImpactAreaOfEffectPlusPctFinal) / 100d)),
            FirstPlacementFactor = Math.Sqrt(Math.Max(0, 1 + Get(Stat.FirestormInitialHitPlacementRadiusPlusPctFinal) / 100d)),
        } };
    }

    async Task BuildHazards(Player p, Live live)
    {
        lock (live.Checkpoint) live.Hazards.Clear();
        var rng = new Random(live.Run.Seed ^ live.Run.Completed * 1297);
        foreach (ushort hash in live.Run.Active)
        {
            if (UltimatumTables.LightningRune(hash) is not { } config) continue;
            var variety = config.Variety;
            int effect = variety.GrantedEffects!.Single();
            var attack = RuneAttack(p, variety, live.Level);
            if (attack.Storm is null)
                throw new InvalidDataException($"Ultimatum rune {variety.Id} has no storm executor");
            for (int i = 0; i < config.Count; i++)
            {
                var at = p.Layout.Near((live.X + rng.Next(-25, 26), live.Y + rng.Next(-25, 26)));
                uint id = await SpawnMonster(p, variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
                    instanceOwned: true, scripted: true, nonBlocking: true,
                    owned: (admitted, body) =>
                    {
                        live.Members.TryAdd(admitted, 0);
                        body.NoRewards = true; body.DamageImmune = true; body.Attack = attack;
                    });
                if (id == 0) throw new InvalidDataException($"Ultimatum rune {variety.Id} could not be spawned");
                lock (live.Checkpoint)
                {
                    live.Members.TryAdd(id, 0);
                    live.Hazards.Add(new(id, AreaTime(p)));
                }
                Keep(p, live, defer: true);
            }
        }
        await BuildTotems(p, live, rng);
        await BuildDaemons(p, live, rng);
    }

    async Task TickHazards(Player p, Live live, double now)
    {
        await TickTotems(p, live, now);
        await TickDaemons(p, live, now);
        for (int i = 0; i < live.Hazards.Count; i++)
        {
            var rune = live.Hazards[i];
            if (now < rune.Next || !p.Area.Monsters.TryGetValue(rune.Id, out var body)
                || body.Dead || body.Attack is not { Storm: { } storm } attack) continue;
            if (rune.Casting)
            {
                await RuneState(p, body, rune.Id, RunePhase.Idle);
                lock (live.Checkpoint) live.Hazards[i] = rune with { Casting = false, ChargeStarted = null };
                Keep(p, live, defer: true);
                continue;
            }
            var at = body.Walk.Position(now);
            var target = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
                .MinBy(peer => Distance(at, peer.Walk.Position(now)));
            bool occupied = target is not null && Distance(at, target.Walk.Position(now)) <= Math.Max(storm.Radius, attack.AreaRadius);
            // Dwell is server calibration; rank four arms faster. Leaving before the dwell ends cancels the charge.
            var charged = rune.Charge(now, occupied, body.Variety!.Id.EndsWith("Rank4", StringComparison.Ordinal) ? .5 : 1, out bool ready);
            lock (live.Checkpoint) live.Hazards[i] = charged;
            if (charged.ChargeStarted != rune.ChargeStarted)
            {
                await RuneState(p, body, rune.Id, charged.ChargeStarted is null ? RunePhase.Idle : RunePhase.Charging);
                Keep(p, live, defer: true);
            }
            if (!ready) continue;
            int generation = ++body.ActionGeneration;
            body.BusyUntil = now + attack.Seconds + storm.Falls * storm.IntervalSeconds;
            lock (live.Checkpoint) live.Hazards[i] = new(rune.Id, body.BusyUntil, true);
            // LightningRuneDaemon and its large variant remove the charging effect at
            // chargestate 3. The storm is no longer a warning once the rune discharges.
            await RuneState(p, body, rune.Id, RunePhase.Discharged);
            Keep(p, live, defer: true);
            // The normal storm path owns native casts, timing, typed hits, defences and all nearby recipients.
            _ = MonsterSwing(target!, rune.Id, body, generation, use: attack);
        }
    }

    enum RunePhase { Idle, Charging, Discharged = 3 }

    static Task RuneState(Player p, SpawnedMonster body, uint id, RunePhase phase)
    {
        if (body.States is not { } states || body.Variety is not { } variety) return Task.CompletedTask;
        int component = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (component < 0) return Task.CompletedTask;
        body.States = states.Set("charging", phase == RunePhase.Idle ? 0 : 1).Set("chargestate", (int)phase);
        return SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, (byte)component, body.States), "Ultimatum rune charge");
    }
}
