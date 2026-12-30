using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string GuardProtection = "kitava_heart_damage_taken";
    const string CartSpawner = "Metadata/Monsters/LeagueBetrayal/CartSpawners/CartEncounterTier";
    const string SiegeSpawner = "Metadata/Monsters/LeagueBetrayal/FortSpawners/FortEncounterTier";
    const string AssassinSpawner = "Metadata/Monsters/LeagueBetrayal/AssassinationSpawners/AssassinationEncounter_Safehouse";

    internal sealed record Guard(uint Id, int Variety, double Born);
    internal sealed record Wave(string Type, (int X, int Y) Cell, int Cart, double Next, int Left, Guard[] Living);

    static void AddPoint(List<Wave> waves, string type, int level, (int X, int Y) cell, double now, Random rng, int cart = -1)
    {
        if (BetrayalSpawners.For(type, level) is not { } rule) return;
        waves.Add(new(type, cell, cart, now + rule.Delay, rule.Count(rng), []));
    }

    static Wave[] FieldWaves(BetrayalRun run, double now, Random rng)
    {
        var plan = run.Plan;
        List<Wave> waves = [];
        if (plan.Raid != null || plan.MastermindStage != 0) return [];
        if (plan.Job == Job.Intervention)
        {
            foreach (var (tier, at) in plan.Spawners)
                AddPoint(waves, tier == 1 ? BetrayalWire.SpawnerTier1 : BetrayalWire.SpawnerTier2, run.Level, at, now, rng);
        }
        else if (plan.Job == Job.Transportation && plan.Carts.Count == 3)
        {
            // The two alternatives of each cart tier have different pools. The
            // assignment of a group to a cart is an estimate.
            for (int tier = 1; tier <= 2; tier++)
            {
                string type = CartSpawner + tier + "_" + rng.Next(1, 3);
                int count = BetrayalSpawners.Placement(type, run.Level)?.Count ?? 0;
                for (int i = 0; i < Math.Min(count, plan.Carts.Count); i++)
                {
                    int cart = tier == 2 ? 0 : 2 - i;
                    AddPoint(waves, type, run.Level, plan.Carts[cart], now, rng, cart);
                }
            }
        }
        else if (plan.Job == Job.Fortification)
        {
            // Rooms contain many possible points. Select from each side without
            // replacement. The group size is in the client, variant and rank mix are estimates.
            foreach (bool inside in new[] { false, true })
            {
                string type = SiegeSpawner + "1_" + rng.Next(1, inside ? 4 : 5) + (inside ? "Interior" : "");
                int count = BetrayalSpawners.Placement(type, run.Level)?.Count ?? 0;
                var cells = plan.Guards.Where(g => (g.Variety == BetrayalPlan.InteriorGuard) == inside)
                    .Select(g => g.Cell).Distinct().ToArray();
                rng.Shuffle(cells);
                for (int i = 0; i < Math.Min(count, cells.Length); i++)
                    AddPoint(waves, type, run.Level, cells[i], now, rng);
                if (plan.Member.Rank >= 2 && count > 0 && cells.Length > count)
                    AddPoint(waves, SiegeSpawner + "2_" + rng.Next(1, 5) + (inside ? "Interior" : ""), run.Level, cells[count], now, rng);
            }
        }
        return [.. waves];
    }

    static (int X, int Y)? SpawnCell(Player player, BetrayalRun run, Wave wave, Random rng, double now)
    {
        var at = wave.Cell;
        bool Floor(int x, int y) => (uint)x < player.Layout.GridW && (uint)y < player.Layout.GridH
            && player.Layout.WalkableFor(x, y, 1) && !player.Barrier.Contains((x, y));
        if (wave.Cart >= 0)
        {
            if (run.TransportState(now) is { } motion) at = CartLeg(run.Plan, motion, wave.Cart).Position;
            if (BetrayalSpawners.Placement(wave.Type, run.Level) is { } group)
                for (int i = 0; i < 8; i++)
                {
                    double angle = rng.NextDouble() * Math.Tau;
                    int distance = rng.Next(group.Near, group.Far + 1);
                    var spot = (at.X + (int)(Math.Cos(angle) * distance), at.Y + (int)(Math.Sin(angle) * distance));
                    if (Floor(spot.Item1, spot.Item2)) return spot;
                }
        }
        return BetrayalPlan.Snap(Floor, at, 6);
    }

    // TableMonsterSpawners Script1 grants the damage-taken lerp (-90 to 0)
    // for 1.5 s at an assassination portal and 3 s on the other two jobs.
    static readonly FrozenDictionary<uint, int>[] Protection = Enumerable.Range(0, 91)
        .Select(i => new Dictionary<uint, int> { [Stat.MonsterDamageTakenPlusPctFinalFromLerp] = i - 90 }.ToFrozenDictionary()).ToArray();

    static void Protect(SpawnedMonster monster, double elapsed, bool assassin)
    {
        int step = (int)(Math.Max(0, elapsed) * (assassin ? 60 : 30));
        var active = monster.TemporaryStats.GetValueOrDefault(GuardProtection);
        if (step >= 90)
        {
            if (active != null) monster.RemoveTemporaryStats(GuardProtection);
            return;
        }
        if (active != Protection[step])
            monster.SetTemporaryStats(GuardProtection, Protection[step]);
    }

    static SpawnedMonster? GuardBody(Player player, BetrayalRun run, Guard guard)
    {
        var body = player.Area.Monsters.GetValueOrDefault(guard.Id);
        return body is { Dead: false, Life: > 0 } && body.Variety?.Row == guard.Variety
            && body.SummonerId == (run.Plan.Raid != null ? null : run.Member) ? body : null;
    }

    static async Task<Guard?> SpawnGuard(Player player, BetrayalRun run, Wave wave, BetrayalSpawners.Row rule, Random rng, double now)
    {
        int variety = rule.Pick(rng);
        if (Monsters.Find(variety) is { Supported: true } add && SpawnCell(player, run, wave, rng, now) is { } at)
        {
            uint id = await SpawnMonster(player, add, run.Level, MonsterRarity.Normal, at.X, at.Y, bulk: true,
                owned: (_, body) =>
                {
                    if (run.Plan.Raid == null)
                    {
                        body.SummonerId = run.Member;
                        body.NoRewards = body.ExcludedFromRemaining = true;
                    }
                    body.Aggro = true;
                    if (wave.Type != GraveyardTomb) Protect(body, 0, run.Plan.Job == Job.Intervention);
                });
            if (id == 0) return null;
            if (run.Plan.MastermindStage == 2 && wave.Type != GraveyardTomb)
                await PlayEmerge(player, id, add);
            return new(id, variety, now);
        }
        return null;
    }

    // Graveyard adds and Unholy Relics support Emerge without a Transitionable
    // component. Tomb defenders use a different WalkEmerge and join the chase on foot.
    static Task PlayEmerge(Player player, uint id, MonsterCatalog.Variety variety)
    {
        if (Emerges.SkillId is not { } skill || Emerges.ClipIndex(variety) == null
            || player.Area.Monsters.GetValueOrDefault(id) is not { Dead: false } body) return Task.CompletedTask;
        double now = AreaTime(player), duration = Emerges.Seconds(variety);
        var at = body.Walk.Position(now);
        body.BusyUntil = Math.Max(body.BusyUntil, now + duration);
        EmergeStartsLocked(player, body, duration);
        return SendWorldRecord(player, id,
            InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, skill, body.NextSequence(), 0x0800, id),
            $"0x01ab {variety.Id} 0x{id:x} emerges for {duration:0.00}s");
    }

    async Task AdvanceGuards(Player player, Live live, double now)
    {
        var run = live.Run;
        if (live.Waves is not { Length: > 0 } waves || now < live.NextGuardCheck) return;
        live.NextGuardCheck = now + .05;
        bool assassin = run.Plan.Job == Job.Intervention, dirty = false;
        for (int i = 0; i < waves.Length; i++)
        {
            var wave = waves[i];
            int active = 0;
            foreach (var guard in wave.Living)
                if (GuardBody(player, run, guard) is { } body)
                {
                    active++;
                    if (wave.Type != GraveyardTomb) Protect(body, now - guard.Born, assassin);
                }
            if (wave.Left <= 0 || now < wave.Next) continue;
            if (BetrayalSpawners.For(wave.Type, run.Level) is not { } rule || rule.Limit > 0 && active >= rule.Limit) continue;
            List<Guard> living = new(active + 1);
            foreach (var guard in wave.Living)
                if (GuardBody(player, run, guard) != null) living.Add(guard);
            var rng = AreaRng(player);
            if (await SpawnGuard(player, run, wave, rule, rng, now) is { } born) living.Add(born);
            waves[i] = wave with { Left = wave.Left - 1, Living = [.. living], Next = now + rule.Interval(rng) };
            dirty = true;
        }
        if (dirty) Persist(player, live);
    }

    // A field mission owns its adds. Safehouse defenders remain in their rooms.
    static async Task ClearGuards(Player player, Live live)
    {
        var waves = live.Waves;
        live.Waves = [];
        uint taserNetId = live.InterventionTaserNetId;
        live.InterventionTaserNetId = 0;
        var pulseTotems = live.ResearchPulseTotemIds;
        live.ResearchPulseTotemIds = [];
        if (waves.Length == 0 && taserNetId == 0 && pulseTotems.Length == 0) return;
        List<uint> removed = [];
        using (ProjectileMutation(player))
        {
            foreach (var wave in waves)
                foreach (var guard in wave.Living)
                {
                    if (GuardBody(player, live.Run, guard) is not { } body) continue;
                    body.RemoveTemporaryStats(GuardProtection);
                    if (live.Run.Plan.Raid != null) continue;
                    body.Dead = true;
                    body.Life = 0;
                    body.ActionGeneration++;
                    player.Area.Monsters.Remove(guard.Id);
                    player.Instance.World.MonsterOrigins.TryRemove(guard.Id, out _);
                    removed.Add(guard.Id);
                }
            if (taserNetId != 0)
            {
                if (player.Area.Monsters.TryGetValue(taserNetId, out var taser))
                {
                    taser.Dead = true;
                    taser.Life = 0;
                    taser.ActionGeneration++;
                    player.Area.Monsters.Remove(taserNetId);
                }
                player.Instance.World.MonsterOrigins.TryRemove(taserNetId, out _);
                removed.Add(taserNetId);
            }
            foreach (uint totemId in pulseTotems)
            {
                if (totemId == 0) continue;
                if (player.Area.Monsters.TryGetValue(totemId, out var totem))
                {
                    totem.Dead = true;
                    totem.Life = 0;
                    totem.ActionGeneration++;
                    player.Area.Monsters.Remove(totemId);
                }
                player.Instance.World.MonsterOrigins.TryRemove(totemId, out _);
                removed.Add(totemId);
            }
            if (removed.Count != 0) player.Area.MonstersVersion++;
        }
        foreach (uint id in removed) await SendWorldRemoval(player, id, "Betrayal guard withdraws");
    }
}
