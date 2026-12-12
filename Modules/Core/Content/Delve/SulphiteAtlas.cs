using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Shrines;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string GuardianPack = "sulphite-guardians";
    const string GuardianType = "Metadata/Monsters/RockGolem/RockGolemDelveSulphite";

    static int GuardianPacks(MapMods mods, Random rng) =>
        (mods.Get(Stat.MapSulphiteVeinsAreGuardedByDelveMonstersGrantingSulphiteOnDeath) > 0 ? 1 : 0)
        + (RandomRolls.Chance(mods.Get(Stat.MapSulphiteVeinsAreGuardedByAdditionalPackChancePct), 100, rng) ? 1 : 0);

    static string GuardianKey(uint id) => $"delve.sulphite.guardian.{id}";

    static async Task SpawnHoard(Player player, SulphiteEncounter encounter, Deposit deposit, int packs)
    {
        if (Packs.Find(GuardianPack) is not { FixedCount: > 0 } pack) return;
        var instance = player.Instance;
        int index = 0;
        for (int copy = 0; copy < packs; copy++)
            foreach (var (row, count) in pack.FixedEntries)
            {
                if (Monsters.Find(row) is not { Supported: true, Id: GuardianType } variety) continue;
                for (int i = 0; i < count; i++)
                {
                    if (player.Closed || player.LeavingArea || player.Instance != instance) return;
                    double angle = Math.Tau * index++ / (packs * pack.FixedCount);
                    int radius = 13 + copy * 5;
                    var at = player.Layout.Near((deposit.X + (int)(radius * Math.Cos(angle)),
                        deposit.Y + (int)(radius * Math.Sin(angle))));
                    await SpawnMonster(player, variety, (byte)encounter.AreaLevel, MonsterRarity.Normal,
                        at.X, at.Y, instanceOwned: true, owned: (id, _) => instance.SetState(GuardianKey(id)));
                }
            }
    }

    static void GuardKilled(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (kill.VarietyId != GuardianType || player.Instance is not { } instance
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(m.ObjectId), m)
            || Packs.Find(GuardianPack) is not { FixedCount: > 0 } pack || !instance.ClearState(GuardianKey(m.ObjectId))) return;

        // The client identifies the pack, but does not publish its payout. Estimate one base
        // deposit per complete pack, shared by nearby accounts like a deposit. No mining buffs.
        var recipients = InGame.Keys.Where(p => p.Instance == instance && p.Connection.PlayerSent && p.PlayerLife > 0
                && !p.Closed && !p.LeavingArea && MapSulphite.Distance(p.Walk.Position(AreaTime(p)), kill.At) <= 150)
            .DistinctBy(PersonalStashOf).ToArray();
        int gain = MapSulphite.Yield(m.Level, MapMods.None, owner: false, recipients.Length) / pack.FixedCount;
        // Commit the whole split before a transfer can discard combat output.
        (ushort Before, ushort After)[] credits;
        try { credits = Saves.Atomically(() => recipients.Select(member => CreditBonusSulphite(member, gain)).ToArray()); }
        catch
        {
            instance.SetState(GuardianKey(m.ObjectId));
            throw;
        }
        for (int i = 0; i < recipients.Length; i++)
        {
            var member = recipients[i];
            var (before, after) = credits[i];
            if (after <= before) continue;
            var packet = InstanceDelve.SulphiteChanged(before, after);
            string reason = $"Guarded Hoards: {before} -> {after}";
            if (member == player && kill.CommittedOutput is { } output) output.Add((packet, reason));
            else kill.Later(async () =>
            {
                if (member.Instance == instance && !member.Closed && !member.LeavingArea)
                    await PlayerOf(member).Send(packet, reason);
            });
        }
    }

    enum Surprise { None, Strongbox, Spirit, Shrine }

    // The client supplies the trigger chance. Relative weights of the three reported
    // results (PoE Vault Delve guide, The Price of Progress) are an equal-weight estimate.
    static Surprise RollSurprise(MapMods mods, Random rng) =>
        RandomRolls.Chance(mods.Get(Stat.MapSulphiteSurprise), 100, rng)
            ? (Surprise)rng.Next((int)Surprise.Strongbox, (int)Surprise.Shrine + 1) : Surprise.None;

    // MMSDelveSpawnMortar is targeted 8..15 cells from the deposit. Near() would add another
    // 6..20 cells, sometimes across a wall. Walk just the local component and prefer clearance
    // for the reward object, keeping Niko's blocker out of its footprint.
    static (int X, int Y) MortarCell(AreaLayout layout, (int X, int Y) origin, (int X, int Y)? niko, Random rng)
    {
        const int min = 8, max = 15;
        double angle = rng.NextDouble() * Math.Tau;
        int radius = rng.Next(min, max + 1);
        double aimX = origin.X + radius * Math.Cos(angle), aimY = origin.Y + radius * Math.Sin(angle);
        var queue = new Queue<(int X, int Y)>();
        var visited = new HashSet<(int X, int Y)> { origin };
        queue.Enqueue(origin);
        var best = origin;
        (bool TooClose, bool NearNiko, bool Narrow, double Distance) score = (true, true, true, double.PositiveInfinity);
        while (queue.TryDequeue(out var cell))
        {
            var (x, y) = cell;
            Visit(x + 1, y); Visit(x - 1, y); Visit(x, y + 1); Visit(x, y - 1);
            // In a tiny pocket, stay on the player's side of the wall even below minimum range.
            double distance = MapSulphite.Distance(cell, origin);
            if (distance < 6) continue;
            var rank = (distance < min, niko is { } npc && MapSulphite.Distance(cell, npc) <= 6,
                !layout.WalkableFor(x, y, 4), double.Hypot(x - aimX, y - aimY));
            if (rank.CompareTo(score) < 0) (best, score) = (cell, rank);
        }
        return best;

        void Visit(int x, int y)
        {
            if ((uint)x >= (uint)layout.GridW || (uint)y >= (uint)layout.GridH
                || (x - origin.X) * (x - origin.X) + (y - origin.Y) * (y - origin.Y) > max * max
                || !visited.Add((x, y)) || layout.Walkable?.Invoke(x, y) == false) return;
            queue.Enqueue((x, y));
        }
    }

    static async Task ReleaseSpirits(Player player, SulphiteEncounter encounter, Deposit deposit)
    {
        var instance = player.Instance;
        if (instance is null) return;
        var rng = AreaRng(player);
        var result = RollSurprise(encounter.Mods, rng);
        if (result == Surprise.None) return;

        // SulphiteProjectileDaemon grants MMSDelveSpawnMortar (one projectile, range
        // 8..15) and TriggeredSummonLesserShrine (10,000 ms). Resolve at the landing cell.
        var origin = (deposit.X, deposit.Y);
        var niko = Volatile.Read(ref encounter.Niko);
        var at = MortarCell(player.Layout, origin, niko is null ? null : (niko.X, niko.Y), rng);

        // Projectiles row 626. A non-damaging mortar uses the same area clock as the reward.
        const string art = "Metadata/Projectiles/DelveSurpriseMortarProjectile";
        var from = ProjectileSession.Vector((deposit.X, deposit.Y));
        var to = ProjectileSession.Vector(at);
        double distance = (to - from).Length;
        if (distance > 0)
        {
            double speed = ProjectileSpeed.CellsPerSecond(750, _ => 0, _ => 0);
            double flight = distance / speed;
            var owner = new ProjectileActorKey(deposit.Id);
            var profile = new ProjectileProfile(art)
            {
                Speed = speed, Radius = 2, Count = 1, Lobbed = true, Range = distance, DirectDamage = false,
            };
            var payload = new ObjectProjectileOffense("sulphite surprise", (_, _) => ProjectileHitResult.Miss)
            {
                Presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(art), flight),
            };
            var session = ProjectilesFor(player);
            session.Advance();
            session.Schedule(ProjectileRuntime.Time(AreaTime(player)),
                () => player.Instance == instance && !player.Closed && !player.LeavingArea,
                () => new(profile, owner, owner, 2, from, to) { Payload = payload });
            await AreaDelay(player, flight);
            if (!CurrentGameWork) return;
            if (player.Instance != instance || player.Closed || player.LeavingArea)
            {
                if (instance.PlayersExcept(player.Id).FirstOrDefault(p => !p.Closed && !p.LeavingArea) is not { } peer) return;
                player = peer;
            }
        }
        switch (result)
        {
            case Surprise.Spirit:
                await MapTorment.SpawnSpiritsAt(player, [at], (byte)encounter.AreaLevel);
                break;
            case Surprise.Strongbox:
                await MapStrongboxes.SpawnAt(player, [new(at.Item1, at.Item2, null, encounter.AreaLevel, encounter.Mods)], rng);
                break;
            case Surprise.Shrine:
                var choices = ShrineCatalog.All.Where(s => s.Lesser && !s.PvPOnly).ToArray();
                if (choices.Length != 0)
                    await ShrineManager.SpawnLesser(player, at, 10, choices[rng.Next(choices.Length)].Id);
                break;
        }
    }
}
