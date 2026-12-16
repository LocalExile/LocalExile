using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Mirage's Astral-touched boss casts the spells of MonsterVarieties FaridunAstralDaemon (the mod's MonsterMetadata): the
    // ring nova (GSFaridunAstralDaemonInitialImpact / DonutImpact / Explosion) and the slowing mines (GTFaridunAstralDaemonSlowMines,
    // GSFaridunAstralDaemonTimeMineExplosion). Their client rows give no spell damage stats, so the hit is the boss's own base
    // hit (Monsters.BaseDamage); the radii, the interval and the mine layout are OUR estimates.
    const double AstralDaemonMinSeconds = 8, AstralDaemonJitterSeconds = 5, AstralDaemonReach = 70;
    const double AstralNovaRadius = 28, AstralNovaCast = 1, AstralMineRadius = 9, AstralMineTelegraph = 1.2, AstralMineStep = .18;
    const int AstralDaemonMines = 3, AstralDaemonChains = 3;
    const string AstralNovaArt = "Metadata/Effects/Spells/monsters_effects/League_Faridun/FaridunAstralAcolyte/donut_hit.ao";

    static readonly RuleTable<GameArea, HashSet<uint>> AstralDaemonBosses = new();

    /// <summary>What an area's Astral-touched bosses left when it had no player: the bosses whose spells paused, and the mine
    /// markers nobody was left to remove. A player entering resumes the one and removes the other.</summary>
    sealed class AstralPause
    {
        public readonly HashSet<uint> Bosses = [];
        public readonly List<uint> Markers = [];
    }
    static readonly RuleTable<GameArea, AstralPause> AstralDaemonParked = new();

    /// <summary>Starts the periodic spells of an Astral-touched boss (once per boss). The loop wakes every
    /// 8 to 13 s (seeded by the boss id, so a run repeats), and casts only while the boss is awake and aggroed with a player
    /// within reach: a nova around the boss, or three mines (an arming marker each) in a line through the nearest player.
    /// It ends at the boss's death, and pauses while its area has no player (<see cref="ResumeAstralDaemons"/>).</summary>
    static void StartAstralDaemon(Player player, uint id)
    {
        var set = AstralDaemonBosses.GetOrCreateValue(player.Area);
        lock (set) if (!set.Add(id)) return;
        _ = AstralDaemonLoop(player, id, set);
    }

    /// <summary>On entering an area, resumes the spells of its living Astral-touched bosses that paused while it was empty,
    /// and removes the mine markers a cast left standing.</summary>
    internal static async Task ResumeAstralDaemons(Player player)
    {
        if (!AstralDaemonParked.TryGetValue(player.Area, out var parked)) return;
        uint[] bosses, markers;
        lock (parked)
        {
            bosses = [.. parked.Bosses];
            markers = [.. parked.Markers];
            parked.Bosses.Clear();
            parked.Markers.Clear();
        }
        foreach (uint marker in markers) await SendWorldRemoval(player, marker, null);
        foreach (uint id in bosses)
            if (player.Area.Monsters.TryGetValue(id, out var boss) && !boss.Dead && boss.Life > 0 || player.Area.DormantMonsters.ContainsKey(id))
                StartAstralDaemon(player, id);
    }

    static async Task AstralDaemonLoop(Player player, uint id, HashSet<uint> set)
    {
        var instance = player.Instance;
        var area = player.Area;
        var frames = player.Frames;
        var random = new Random(unchecked((int)(id * 0x9E3779B1u)));
        Player? Runner()
        {
            if (!CurrentGameWork) return null;
            bool Here(Player m) => !m.Closed && !m.LeavingArea && ReferenceEquals(m.Instance, instance) && ReferenceEquals(m.Area, area);
            if (Here(player)) return player;
            return frames.Players().FirstOrDefault(m => Here(m) && m.Connection.PlayerSent);
        }
        // Out of the running set before it is parked, so a player entering in between starts it again.
        bool parkedOut = false;
        void Park()
        {
            parkedOut = true;
            lock (set) set.Remove(id);
            var parked = AstralDaemonParked.GetOrCreateValue(area);
            lock (parked) parked.Bosses.Add(id);
        }
        try
        {
            while (true)
            {
                if (Runner() is not { } waiter) { Park(); return; }
                await AreaDelay(waiter, AstralDaemonMinSeconds + random.NextDouble() * AstralDaemonJitterSeconds);
                if (Runner() is not { } runner) { Park(); return; }
                if (!area.Monsters.TryGetValue(id, out var boss))
                {
                    if (area.DormantMonsters.ContainsKey(id)) continue;
                    return;
                }
                if (boss.Dead || boss.Life == 0) return;
                if (!boss.Aggro || boss.Asleep) continue;
                double now = AreaTime(runner);
                var at = boss.Walk.Position(now);
                var near = frames.Players()
                    .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area) && p.Connection.PlayerSent && p.PlayerLife > 0)
                    .Select(p => (Player: p, Spot: p.Walk.Position(AreaTime(p))))
                    .Where(t => AstralDistance(t.Spot, at) <= AstralDaemonReach)
                    .OrderBy(t => AstralDistance(t.Spot, at)).ToArray();
                if (near.Length == 0) continue;
                var variety = boss.Variety;
                var (min, max) = variety is null ? (15, 25) : Monsters.BaseDamage(variety, (byte)boss.Level) ?? (15, 25);
                var packet = DamagePacket.Of(DamageType.Physical, min, max);
                bool nova = random.Next(2) == 0;
                Console.WriteLine($"[map-content] astral-touched boss 0x{id:x} casts {(nova ? "the nova" : "the mines")} at ({at.X}, {at.Y})");
                if (nova) await AstralNova(runner, Runner, boss, at, packet);
                else await AstralMines(runner, Runner, boss, at, near[0].Spot, packet);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] astral-touched boss 0x{id:x} spells ended: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (!parkedOut) lock (set) set.Remove(id);
        }
    }

    static double AstralDistance((int X, int Y) a, (int X, int Y) b) =>
        Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    // A cast outlives its delays, so it asks for a player still in the area after each (as a strongbox daemon's storm does):
    // the one who started it may have left.
    static async Task AstralNova(Player runner, Func<Player?> current, SpawnedMonster boss, (int X, int Y) at, DamagePacket packet)
    {
        await AreaDelay(runner, AstralNovaCast);
        if (boss.Dead || boss.Life == 0 || current() is not { } member) return;
        await AstralArt(member, at, AstralNovaArt, 1.2, play: true);
        await AstralHit(member, boss, at, AstralNovaRadius, packet, chains: 0);
    }

    static async Task AstralMines(Player runner, Func<Player?> current, SpawnedMonster boss, (int X, int Y) at, (int X, int Y) target,
        DamagePacket packet)
    {
        var area = runner.Area;
        double length = Math.Max(1, AstralDistance(at, target));
        double dx = (target.X - at.X) / length, dy = (target.Y - at.Y) / length;
        var mines = new List<(int X, int Y)>();
        for (int i = 0; i < AstralDaemonMines; i++)
            mines.Add(runner.Layout.Near((target.X + (int)Math.Round(dx * i * 8), target.Y + (int)Math.Round(dy * i * 8))));
        var markers = new List<uint>();
        foreach (var spot in mines)
        {
            uint marker = runner.TakeObjectId();
            await SendWorldCreate(runner, marker, InstanceEntities.CreateObject(marker,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(spot.X, spot.Y, MineMarker).Blob()), null);
            await SendWorldRecord(runner, marker, InstanceProtocol.EnterWakeZone(marker), null);
            markers.Add(marker);
        }
        await AreaDelay(runner, AstralMineTelegraph);
        for (int i = 0; i < mines.Count; i++)
        {
            // Nobody is left to send the removal through: the next player to enter removes the markers still standing.
            if (current() is not { } member)
            {
                var parked = AstralDaemonParked.GetOrCreateValue(area);
                lock (parked) parked.Markers.AddRange(markers.Skip(i));
                return;
            }
            if (!boss.Dead && boss.Life > 0) await AstralHit(member, boss, mines[i], AstralMineRadius, packet, AstralDaemonChains);
            await SendWorldRemoval(member, markers[i], null);
            if (i + 1 < mines.Count) await AreaDelay(member, AstralMineStep);
        }
    }

    static async Task AstralArt(Player runner, (int X, int Y) at, string art, double seconds, bool play)
    {
        uint id = runner.TakeObjectId();
        await SendWorldCreate(runner, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, art).Blob()), null);
        await SendWorldRecord(runner, id, InstanceProtocol.EnterWakeZone(id), null);
        if (play) await SendWorldRecord(runner, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1), null);
        SendAfter(runner, seconds, async () => await SendWorldRemoval(runner, id, null));
    }

    /// <summary>A hit on every player within the radius through their own defences (as a strongbox daemon's), then the Astral
    /// Chains: Grasping Vines stacks, which slow movement and break by moving.</summary>
    static async Task AstralHit(Player runner, SpawnedMonster boss, (int X, int Y) at, double radius, DamagePacket packet, int chains)
    {
        var victims = runner.Frames.Players().Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, runner.Instance)
            && ReferenceEquals(p.Area, runner.Area) && p.Connection.PlayerSent && p.PlayerLife > 0
            && AstralDistance(p.Walk.Position(AreaTime(p)), at) <= radius).ToArray();
        foreach (var player in victims)
        {
            int amount = (int)Math.Clamp(packet.Roll(AreaRng(player)).MinTotal, 0, int.MaxValue);
            if (amount <= 0 || player.Immune || InGracePeriod(player)
                || !TrySyntheticEnemyHit(player, DamageType.Physical, amount, block: true, spell: true, suppress: true, out var hit, boss)) continue;
            if (hit.Damage > 0)
            {
                var stats = CharacterPlayerStats(player);
                ApplyPlayerAilmentsLocked(player, DamagePacket.Of(DamageType.Physical, amount, amount), hit.Taken,
                    false, hit.Blocked, AreaTime(player), stats);
            }
            if (chains > 0 && player.PlayerLife > 0)
                using (ProjectileMutation(player, advance: false))
                    AddHitGraspingVinesLocked(player, chains, AreaTime(player));
            await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "astral-touched boss hit");
            await SendPlayerEnergyShield(player);
            if (hit.Mana != hit.ManaBefore) await SendPlayerMana(player, "astral-touched boss mana");
            if (player.PlayerLife > 0) await SendRage(player);
            if (player.PlayerLife == 0) await PlayerDied(player, "death from an Astral-touched boss");
        }
    }
}
