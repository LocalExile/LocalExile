using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;
using static Program;

/// <summary>
/// The threshold banishment: the Shaper throws the player out of his arena into his memory of an old place
/// (<see cref="AtlasBosses.BanishAreas"/>, the Path of Endurance in his own starry environments) and a way back opens once
/// the memory's boss is beaten. The arena itself only waits — it keeps its shield up and plays no skill
/// (<see cref="ShaperFight"/>'s banish phase) — so this is the only thing that runs for the player while he is away, and
/// it runs off the connection, not the arena.
/// <para>It is held here rather than in the fight because the fight belongs to the arena's instance: the player's
/// connection outlives the area change, and the tick hook keeps firing for it wherever it is. The way back is opened by
/// <see cref="Killed"/> — the monster kill hook — as a portal at the beaten boss, like the original's: the player leaves
/// when he walks into it, not on a timer (the player's report of the original, live 2026-11-19). The timer only covers a
/// memory whose boss could not be placed.</para>
/// </summary>
static class ShaperBanish
{
    sealed class Trip
    {
        public ushort Arena, Vault;
        public byte Level;
        public int Phase;
        public string Boss = "";
        public uint Placed;
        public SpawnedMonster? PlacedBoss;
        public uint BossMaxLife, BossLifeAtStart;
        public double BanishStartedAt, BackAt;
        public SpawnedMonster ShaperBoss = null!;
        public Func<uint, Task> PublishShaperLife = null!;
        public PendingTransfer? Transfer;
        // The boss is placed once, and the way back is taken once.
        public bool Placing, PlacementFailed, Back, BossKilled;
        public bool TransitionSuppressed;
        public double? BossDefeatedAt;
        // The portal the beaten memory leaves behind: where it stands, the object drawing it, and whether it is up. The
        // player walks into it to leave, as in the original, rather than being pulled out the moment the boss dies.
        public (int X, int Y) DoorAt;
        public (int X, int Y) ReturnCell;
        public uint Door;
        public bool DoorOpen;
        // The trip retires only after the return walk state and client teleport packet are both committed.
        public bool TeleportingToArena;
        // `shaperDebug.fastBanishReturn` skips the memory boss for automated round-trip verification.
        public bool FastReturn;
    }

    sealed class ShaperHealing
    {
        public double NextHealAt;
        public bool BossKilled;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, ShaperHealing> shaperHealing = new();
    static readonly Dictionary<string, Trip> trips = [];

    /// <summary>Throws the player into a randomly selected Shaper passage and remembers the return trip. The boss is fixed
    /// by phase: 0 is The Uncreated, 1 is The Unshaped. False when no passage layout is known.</summary>
    /// <param name="phase">Shaper intermission phase: 0 (The Uncreated) or 1 (The Unshaped).</param>
    /// <param name="shaperBoss">The current Shaper instance whose life regenerates during this trip.</param>
    /// <param name="publishShaperLife">Broadcasts a Shaper life update to the arena after each regeneration tick.</param>
    /// <param name="fastReturn">Open the way back beside the player on the first passage tick for automated round-trip checks.</param>
    internal static async Task<bool> Send(Player player, double now, byte level, int phase, SpawnedMonster shaperBoss,
        Func<uint, Task> publishShaperLife, bool? fastReturn = null)
    {
        if (phase is not 0 and not 1) return false;
        var pool = AtlasBosses.BanishAreas
            .Where(a => AreaTransitionCatalog.HashOf(a) is not null)
            .ToArray();
        // Keep the encounter's authored passage layouts random; their map-boss rows do not select this phase's memory boss.
        if (pool.Length == 0) return false;
        string area = pool[Random.Shared.Next(pool.Length)];
        ushort vault = AreaTransitionCatalog.HashOf(area)!.Value;
        var trip = new Trip
        {
            Arena = player.Layout.Hash,
            Vault = vault,
            Level = level,
            Phase = phase,
            Boss = phase == 0 ? AtlasBosses.ShaperUncreated : AtlasBosses.ShaperUnshaped,
            BanishStartedAt = now,
            BackAt = now + AtlasBosses.BanishTimeoutSeconds,
            ShaperBoss = shaperBoss,
            BossMaxLife = shaperBoss.MaxLife,
            BossLifeAtStart = shaperBoss.Life,
            PublishShaperLife = publishShaperLife,
            ReturnCell = player.Walk.Position(player.Clock.Elapsed.TotalSeconds),
            FastReturn = fastReturn ?? BossSkillTuning.ShaperDebug.FastBanishReturn,
        };
        lock (shaperBoss)
        {
            var healing = shaperHealing.GetValue(shaperBoss, _ => new());
            healing.BossKilled = false;
            healing.NextHealAt = now + 1;
        }
        string who = CharacterName(player);
        bool failed = false;
        PendingTransfer? transfer = null;
        transfer = new PendingTransfer(vault, 0, false, AtSpawn: true)
        {
            Done = response =>
            {
                if (response.Ok) return;
                lock (trips)
                {
                    failed = true;
                    if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip)
                        && ReferenceEquals(trip.Transfer, transfer))
                        trips.Remove(who);
                }
            },
        };
        trip.Transfer = transfer;
        lock (trips) trips[who] = trip;
        await ChangeArea(player, transfer, "the Shaper's banishment");
        // The callback covers both a synchronous refusal and a later Auth rejection. PendingTransfer itself is cleared
        // as soon as Transfer claims it, before Auth answers, so its absence does not mean that the move failed.
        lock (trips)
            if (failed) return false;
        Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] banished {CharacterName(player)} to {area}"
            + $" (phase {phase + 1}: {trip.Boss})");
        return true;
    }

    /// <summary>True when this character's trip has completed or was cancelled (including an absent trip).
    /// The caller may retain the old area's Player across a transfer; only the character name identifies the trip.</summary>
    internal static bool Returned(Player player)
    {
        lock (trips) return !trips.ContainsKey(CharacterName(player));
    }

    /// <summary>True only after this character's designated memory boss was killed; the latch remains until the return trip
    /// commits in the arena and removes the trip. This is distinct from <see cref="Returned"/>.</summary>
    internal static bool BossDefeated(Player player)
    {
        lock (trips) return trips.TryGetValue(CharacterName(player), out var trip) && trip.BossKilled;
    }

    /// <summary>When this character's designated memory boss died, retained until its return trip is cleared.</summary>
    internal static double? BossDefeatedAt(Player player)
    {
        lock (trips) return trips.TryGetValue(CharacterName(player), out var trip) ? trip.BossDefeatedAt : null;
    }

    /// <summary>Called only after the trip's designated memory boss has been matched by the kill hook.</summary>
    internal static void BossDefeatedAt(Player player, double now)
    {
        Trip? trip;
        lock (trips) trips.TryGetValue(CharacterName(player), out trip);
        if (trip is not null) MarkBossDefeatedAt(player, trip, now);
    }

    /// <summary>Whether the generated Path of Endurance's internal "Arena" teleport is hidden for this trip. The
    /// memory boss stands at that teleport's origin, at the end of the passage; the extra shortcut must not be shown.</summary>
    internal static bool HideTransition(Player player, AreaTransitionObject transition)
    {
        if (transition.TeleportTo is null || transition.Label != AreaTransitionCatalog.LabelHash("Arena")) return false;
        lock (trips)
            return trips.TryGetValue(CharacterName(player), out var trip)
                && !trip.Back && player.Layout.Hash == trip.Vault;
    }

    static void MarkBossDefeatedAt(Player player, Trip trip, double now)
    {
        string who = CharacterName(player);
        lock (trip.ShaperBoss)
        {
            var healing = shaperHealing.GetValue(trip.ShaperBoss, _ => new());
            lock (trips)
            {
                if (!trips.TryGetValue(who, out var current) || !ReferenceEquals(current, trip) || trip.BossKilled) return;
                trip.BossKilled = true;
                trip.BossDefeatedAt = now;
                healing.BossKilled = true;
            }
        }
    }

    static void ForgetIfCurrent(string who, Trip trip)
    {
        lock (trips)
            if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip))
                trips.Remove(who);
    }

    /// <summary>Removes this character's trip on a real disconnect, while preserving an accepted area hand-over.</summary>
    internal static void Closing(Player player)
    {
        if (player.LeavingArea || player.PendingTransfer is not null || player.TransferAccepted
            || player.TransferredTo is not null) return;
        lock (trips) trips.Remove(CharacterName(player));
    }

    /// <summary>The memory's boss was beaten: the way back opens as a portal where it fell. Anything else the player kills
    /// in there is ignored, so the four corners of the area cannot be used to leave early.</summary>
    internal static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Closed || !player.Connection.PlayerSent) return;
        string who = CharacterName(player);
        Trip? trip;
        lock (trips) trips.TryGetValue(who, out trip);
        if (trip is null || trip.Back || trip.DoorOpen || trip.BossKilled || trip.Boss.Length == 0) return;
        if (player.Layout.Hash != trip.Vault) return;
        if (!string.Equals(kill.Monster.VarietyId, trip.Boss, StringComparison.OrdinalIgnoreCase)) return;
        await CompleteBoss(player, trip, (kill.Monster.X, kill.Monster.Y), player.Clock.Elapsed.TotalSeconds);
    }

    /// <summary>The canonical kill hook includes deaths credited to minions and developer kill commands, unlike
    /// <see cref="GameEvents.MonsterKilled"/> which is only raised for player-kill reward paths.</summary>
    internal static void OnKill(KillContext kill)
    {
        if (kill.Player.Closed || !kill.Player.Connection.PlayerSent) return;
        string who = CharacterName(kill.Player);
        Trip? trip;
        lock (trips) trips.TryGetValue(who, out trip);
        if (trip is null || trip.Back || trip.DoorOpen || trip.BossKilled || trip.Boss.Length == 0
            || kill.Player.Layout.Hash != trip.Vault
            || !string.Equals(kill.VarietyId, trip.Boss, StringComparison.OrdinalIgnoreCase)) return;
        kill.Later(() => CompleteBoss(kill.Player, trip, kill.At, kill.Player.Clock.Elapsed.TotalSeconds));
    }

    static async Task CompleteBoss(Player player, Trip trip, (int X, int Y) at, double now)
    {
        MarkBossDefeatedAt(player, trip, now);
        await Open(player, trip, at);
    }

    /// <summary>Opens the portal back at the boss's corpse: <c>shaper_portal/rig.ao</c>, whose default clip is the looping
    /// <c>townportal</c>, so the effect is a door that is already open and needs no animation packet of its own. The
    /// player is not moved; <see cref="Tick"/> takes him out once he walks into it.</summary>
    static async Task Open(Player player, Trip trip, (int X, int Y) at)
    {
        string who = CharacterName(player);
        var doorAt = player.Layout.WalkableFor(at.X, at.Y, 0) ? at : Around(player, at, 2);
        uint doorId;
        lock (trips)
        {
            if (!trips.TryGetValue(who, out var current) || !ReferenceEquals(current, trip)
                || trip.Back || trip.DoorOpen) return;
            lock (player.Area.Monsters) doorId = player.TakeObjectId();
            trip.DoorOpen = true;
            trip.DoorAt = doorAt;
            trip.Door = doorId;
        }
        var door = new EffectObject(doorAt.X, doorAt.Y, AtlasBosses.ShaperPortalArt)
        {
            Flags0 = EffectObject.FixedRotation,
        };
        await Program.Send(player,
            InstanceEntities.CreateObject(doorId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), door.Blob()),
            null);
        await Program.Send(player, InstanceProtocol.EnterWakeZone(doorId), null);
        Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] the way back to the arena opens at ({doorAt.X}, {doorAt.Y})"
            + $" for {CharacterName(player)}");
    }

    /// <summary>Places the memory's boss, then holds the player until he walks through the way back.</summary>
    internal static async Task Tick(Player player)
    {
        if (player.Closed || !player.Connection.PlayerSent || player.LeavingArea) return;
        string who = CharacterName(player);
        Trip? trip;
        lock (trips) trips.TryGetValue(who, out trip);
        if (trip is null) return;
        if (!trip.TransitionSuppressed)
        {
            trip.TransitionSuppressed = true;
            await UpdateShownTransitions(player, "Shaper banishment passage endpoint");
        }
        if (trip.Back && player.Layout.Hash == trip.Arena)
        {
            var to = player.Layout.Near(trip.ReturnCell);
            lock (trips)
            {
                if (!trips.TryGetValue(who, out var current) || !ReferenceEquals(current, trip)
                    || trip.TeleportingToArena) return;
                trip.TeleportingToArena = true;
            }
            try
            {
                player.Walk.Teleport(to.X, to.Y, player.Clock.Elapsed.TotalSeconds);
                await Program.Send(player, InstanceProtocol.Teleport(player.Id, to.X, to.Y), null);
                lock (trips)
                {
                    if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip))
                    {
                        trip.TeleportingToArena = false;
                        trips.Remove(who);
                    }
                }
            }
            catch
            {
                lock (trips)
                    if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip))
                        trip.TeleportingToArena = false;
                throw;
            }
            return;
        }
        if (player.Layout.Hash != trip.Vault)
        {
            // PendingTransfer is cleared while Auth handles it. Do not retire an outbound trip merely because the
            // player is still standing in the arena during that window; only a settled move to some other area cancels it.
            if (player.Layout.Hash != trip.Arena && player.PendingTransfer is null)
                ForgetIfCurrent(who, trip);
            return;
        }
        bool doorOpen, place = false;
        (int X, int Y) doorAt;
        lock (trips)
        {
            if (!trips.TryGetValue(who, out var current) || !ReferenceEquals(current, trip) || trip.Back) return;
            doorOpen = trip.DoorOpen;
            doorAt = trip.DoorAt;
            if (!doorOpen && !trip.FastReturn && !trip.Placing)
            {
                trip.Placing = true;
                place = true;
            }
        }
        // A test trip opens the way back beside the player on its first tick instead of placing the memory's boss.
        if (trip.FastReturn && !doorOpen)
        {
            await Open(player, trip, player.Walk.Position(player.Clock.Elapsed.TotalSeconds));
            return;
        }
        if (place)
        {
            bool placed = await Place(player, trip);
            if (!placed)
                lock (trips)
                    if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip))
                        trip.PlacementFailed = true;
        }
        if (!doorOpen && !trip.BossKilled && trip.PlacedBoss is { } placedBoss
            && (placedBoss.Dead || placedBoss.Life == 0))
        {
            double now = player.Clock.Elapsed.TotalSeconds;
            await CompleteBoss(player, trip, placedBoss.Walk.Position(now), now);
            doorOpen = trip.DoorOpen;
            doorAt = trip.DoorAt;
        }
        await HealShaper(trip, player.Clock.Elapsed.TotalSeconds);
        if (doorOpen)
        {
            var here = player.Walk.Position(player.Clock.Elapsed.TotalSeconds);
            int dx = here.X - doorAt.X, dy = here.Y - doorAt.Y;
            if (dx * dx + dy * dy <= (int)(AtlasBosses.ReturnPortalRadius * AtlasBosses.ReturnPortalRadius))
            {
                await Back(player, trip);
                return;
            }
        }
        if (player.Clock.Elapsed.TotalSeconds < trip.BackAt) return;
        // The timeout is a safety exit for a missing/failed boss placement (and the explicit debug shortcut), never a
        // way to skip a living Uncreated or Unshaped.
        if (!trip.PlacementFailed && !trip.FastReturn) return;
        await Back(player, trip);
    }

    static async Task HealShaper(Trip trip, double now)
    {
        if (trip.BossKilled || trip.BossMaxLife == 0) return;
        uint life;
        lock (trip.ShaperBoss)
        {
            var shared = shaperHealing.GetValue(trip.ShaperBoss, _ => new());
            if (shared.BossKilled || now < shared.NextHealAt) return;
            shared.NextHealAt = now + 1;
            uint increment = Math.Max(1u, trip.BossMaxLife / 200);
            if (trip.ShaperBoss.Life >= trip.BossMaxLife) return;
            trip.ShaperBoss.Life = (uint)Math.Min((ulong)trip.BossMaxLife,
                (ulong)trip.ShaperBoss.Life + increment);
            life = trip.ShaperBoss.Life;
        }
        await trip.PublishShaperLife(life);
    }

    static async Task Back(Player player, Trip trip)
    {
        string who = CharacterName(player);
        bool failed = false;
        PendingTransfer? transfer = null;
        transfer = new PendingTransfer(trip.Arena, 0, false, AtSpawn: true)
        {
            Done = response =>
            {
                if (response.Ok) return;
                lock (trips)
                {
                    if (!trips.TryGetValue(who, out var current) || !ReferenceEquals(current, trip)
                        || !ReferenceEquals(trip.Transfer, transfer)) return;
                    failed = true;
                    trip.Back = false;
                }
            },
        };
        lock (trips)
        {
            if (player.PlayerLife == 0 || !trips.TryGetValue(who, out var current)
                || !ReferenceEquals(current, trip) || trip.Back) return;
            trip.Back = true;
            trip.Transfer = transfer;
        }
        await ChangeArea(player, transfer, "the Shaper drags him back to the fight");
        lock (trips)
        {
            if (failed) return;
            // The server may synchronously abort after PlayerLeaving but before it claims the ticket. Auth failures
            // use Done above; this covers only a settled no-transfer path, not the PendingTransfer-cleared Auth window.
            if (trips.TryGetValue(who, out var current) && ReferenceEquals(current, trip)
                && ReferenceEquals(trip.Transfer, transfer) && player.Layout.Hash == trip.Vault
                && !player.LeavingArea && player.PendingTransfer is null)
            {
                trip.Back = false;
                trip.Transfer = null;
                return;
            }
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] {CharacterName(player)} takes the way back to the arena"
            + $"{(trip.DoorOpen ? " through the portal" : " (the timer)")}");
    }

    /// <summary>Drops every in-flight banishment when the module unloads: a trip left behind by a hot reload would
    /// otherwise hold the player's character name in a dictionary the new module never reads.</summary>
    internal static IDisposable CleanupOnUnload() => new UnloadCleanup();

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose()
        {
            lock (trips) trips.Clear();
        }
    }

    // The generated Path of Endurance's Arena transition origin is the authored end of the passage. If a layout lacks
    // that local gate, use its farthest authored mapboss point as a data-backed fallback; never invent a spawn-relative
    // endpoint.
    static async Task<bool> Place(Player player, Trip trip)
    {
        var walkable = player.Layout.Walkable;
        if (Monsters.Find(trip.Boss) is not { Supported: true } variety || walkable is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] the memory boss cannot be placed ({trip.Boss}; no variety or walk grid)");
            return false;
        }
        // Path of Endurance layouts may expose their authored boss room as mapboss1, mapboss2, or another numbered
        // variant rather than the generic mapboss name. Any recognized authored boss point is a valid endpoint here:
        // WorldAreas.Bosses describes the passage's ordinary boss, while this trip supplies its memory boss.
        // The authored Arena teleport is the end of the passage. It is intentionally hidden from the client by
        // HideTransition, but its origin remains the stable placement anchor for both short and long layouts.
        var point = player.Layout.AreaTransitions
            .Select(t => t.Transition)
            .Where(t => t.TeleportTo is not null && t.Label == AreaTransitionCatalog.LabelHash("Arena"))
            .Select(t => new AreaPopulation.RoomPoint("shaper_passage_endpoint", t.GridX, t.GridY))
            .FirstOrDefault()
            ?? AreaPopulation.LoadPoints(player.Layout.Id, player.Seed, [])
                .Where(p => AreaPopulation.BossPoint(p.Name) is { Count: > 0 })
                .OrderByDescending(p => (p.X - player.Layout.SpawnX) * (p.X - player.Layout.SpawnX)
                    + (p.Y - player.Layout.SpawnY) * (p.Y - player.Layout.SpawnY))
                .FirstOrDefault();
        if (point is null || AreaPopulation.BossCell(point, walkable) is not { } spot)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] the passage has no authored walkable endpoint ({player.Layout.Id})");
            return false;
        }
        trip.Placed = await SpawnMonster(player, variety, trip.Level, MonsterRarity.Unique, spot.X, spot.Y,
            owned: (_, placedBoss) => trip.PlacedBoss = placedBoss);
        Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] the memory of {variety.Name} wakes at the passage endpoint ({spot.X}, {spot.Y})"
            + $" as 0x{trip.Placed:x}");
        return trip.Placed != 0;
    }

    // A walkable cell near a portal/corpse anchor, used only if the anchor itself is not walkable.
    static (int X, int Y) Around(Player player, (int X, int Y) from, int cells)
    {
        for (int radius = cells; radius <= cells + 6; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double angle = Math.Tau * step / 8;
                int x = from.X + (int)Math.Round(Math.Cos(angle) * radius);
                int y = from.Y + (int)Math.Round(Math.Sin(angle) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((from.X, from.Y));
    }

}
