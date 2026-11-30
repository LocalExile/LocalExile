using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    public sealed record Rune(uint Id, double Next, bool Casting = false);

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
        live.Hazards.Clear();
        var rng = new Random(live.Run.Seed ^ live.Run.Completed * 1297);
        foreach (ushort hash in live.Run.Active)
        {
            if (UltimatumTables.LightningRune(hash) is not { } config) continue;
            var variety = config.Variety;
            int effect = variety.GrantedEffects!.Single();
            var attack = RuneAttack(p, variety, live.Level);
            if (attack.Storm is null || attack.Damage.IsZero)
                throw new InvalidDataException($"Ultimatum rune {variety.Id} has no storm executor");
            for (int i = 0; i < config.Count; i++)
            {
                var at = p.Layout.Near((live.X + rng.Next(-25, 26), live.Y + rng.Next(-25, 26)));
                uint id = await SpawnMonster(p, variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
                    instanceOwned: true, scripted: true, nonBlocking: true,
                    ownedKit: [new(effect, attack, 0)],
                    owned: (_, body) => { body.NoRewards = true; body.EntranceGrace = true; });
                if (id == 0) throw new InvalidDataException($"Ultimatum rune {variety.Id} could not be spawned");
                live.Members.TryAdd(id, 0);
                live.Hazards.Add(new(id, AreaTime(p)));
                Keep(p, live);
                if (p.Area.Monsters.TryGetValue(id, out var monster)) monster.EntranceGrace = false;
            }
        }
    }

    async Task TickHazards(Player p, Live live, double now)
    {
        for (int i = 0; i < live.Hazards.Count; i++)
        {
            var rune = live.Hazards[i];
            if (now < rune.Next || !p.Area.Monsters.TryGetValue(rune.Id, out var body)
                || body.Dead || body.Attack is not { Storm: { } storm } attack) continue;
            if (rune.Casting)
            {
                await RuneState(p, body, rune.Id, false);
                live.Hazards[i] = rune with { Casting = false };
                continue;
            }
            var at = body.Walk.Position(now);
            var target = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
                .MinBy(peer => Distance(at, peer.Walk.Position(now)));
            if (target is null || Distance(at, target.Walk.Position(now)) > Math.Max(storm.Radius, attack.AreaRadius)) continue;
            await RuneState(p, body, rune.Id, true);
            int generation = ++body.ActionGeneration;
            body.BusyUntil = now + attack.Seconds + storm.Falls * storm.IntervalSeconds;
            live.Hazards[i] = new(rune.Id, body.BusyUntil, true);
            // The normal storm path owns native casts, timing, typed hits, defences and all nearby recipients.
            _ = MonsterSwing(target, rune.Id, body, generation, use: attack);
        }
    }

    static Task RuneState(Player p, SpawnedMonster body, uint id, bool charging)
    {
        if (body.States is not { } states || body.Variety is not { } variety) return Task.CompletedTask;
        int component = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (component < 0) return Task.CompletedTask;
        body.States = states.Set("charging", charging ? 1 : 0).Set("chargestate", charging ? 1 : 0);
        return SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, (byte)component, body.States), "Ultimatum rune charge");
    }
}
