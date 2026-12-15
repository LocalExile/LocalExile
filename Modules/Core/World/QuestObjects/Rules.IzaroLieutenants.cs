using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

static partial class QuestobjectsRules
{
    // A lieutenant of Izaro's (IzaroLieutenants): the arena's own, on a small elevator (Lift), or one an earlier trial left
    // (Carried: the effect it was left as), in an alcove behind Railing. It does nothing until it is up (or comes out of the
    // alcove); a returning one's buff is on Izaro while Buff is set.
    sealed class LieutenantSlot(IzaroEffects.Effect effect, uint id, SpawnedMonster monster, byte transitionable)
    {
        public readonly IzaroEffects.Effect Effect = effect;
        public readonly uint Id = id;
        public readonly SpawnedMonster Monster = monster;
        public readonly byte Transitionable = transitionable;
        public (uint Id, AreaPopulation.RoomObject At)? Lift;
        public string? Carried;
        public uint? Railing;
        public ushort Buff;
    }

    // LieutenantSkeletonBoss*.ot's Transitionable: 2 raising, 3 raised and active. Its on_transition_to_2 is the server's:
    // the server plays the rise (Art/Models/MONSTERS/skeleton/rig.amd: 175 lift_raise_bow, 176 lift_raise_sword_shield,
    // both 10.7 s), as the gargoyles'.
    const byte LieutenantRaising = 2, LieutenantRaised = 3;
    const uint LieutenantBowRaiseClip = 175, LieutenantRaiseClip = 176;

    static uint LieutenantRaise(LieutenantSlot l) =>
        l.Effect.Variety.Contains("Ranged", StringComparison.Ordinal) ? LieutenantBowRaiseClip : LieutenantRaiseClip;

    static bool LieutenantDead(Player player, LieutenantSlot l) =>
        l.Monster.Dead || l.Monster.Life == 0 || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(l.Id), l.Monster);

    // The arena's lieutenants, one on each small elevator, down in its hole.
    static async Task PlaceIzaroLieutenants(Player player, IzaroArena arena)
    {
        var lieutenants = IzaroEffects.Of(IzaroLieutenants.Mechanic, arena.Trial.Tier, returning: false);
        for (int i = 0; i < Math.Min(lieutenants.Count, arena.Lifts.Count); i++)
            if (await SpawnIzaroLieutenant(player, lieutenants[i], FacingCentre(arena, arena.Lifts[i].At)) is { } slot)
            {
                slot.Lift = arena.Lifts[i];
                arena.Lieutenants.Add(slot);
            }
    }

    // Out of the AI and taking no hits until it is up (what rises can be hit only once it has risen, live). Not kept with
    // the instance (the arena places it again).
    static async Task<LieutenantSlot?> SpawnIzaroLieutenant(Player player,
        IzaroEffects.Effect effect, AreaPopulation.RoomObject at)
    {
        if (Monsters.Find(effect.Variety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's lieutenant {effect.Id}: {effect.Variety} cannot be created");
            return null;
        }
        byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        // With its weapons in its Inventories (as Izaro's: without them it swung empty-handed, live 2026-11-11).
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, at.X, at.Y, rotation: at.Angle,
            placement: MonsterPlacement.Established, ownedLooks: variety.Weapons);
        if (player.Area.Monsters.GetValueOrDefault(id) is not { } m) return null;
        (m.BusyUntil, m.Aggro, m.EntranceGrace, m.SummonerId, m.ScriptHeld) = (double.PositiveInfinity, false, true, 0, true);
        return new LieutenantSlot(effect, id, m, (byte)variety.ComponentsOrBase.ToList().IndexOf("Transitionable"));
    }

    // It fights: out of its rise (seconds), into the AI, with its skills (IzaroSkills) between the AI's swings.
    static void WakeIzaroLieutenant(Player player, LieutenantSlot l,
        double seconds, Func<bool> here)
    {
        if (LieutenantDead(player, l)) return;
        (l.Monster.BusyUntil, l.Monster.Aggro, l.Monster.EntranceGrace, l.Monster.ScriptHeld) = (AreaTime(player) + seconds, true, false, false);
        _ = IzaroSkills.Run(player, l.Id, l.Monster, here);
    }

    // The arena's lieutenants rise one at a time, the first with Izaro (the original, live; the interval is the user's choice).
    static async Task RaiseIzaroLieutenants(Player player, IzaroArena arena,
        Func<bool> here)
    {
        try
        {
            var order = arena.Lieutenants.Where(l => l.Lift is not null).OrderBy(_ => AreaRng(player).Next()).ToList();
            for (int k = 0; k < order.Count; k++)
            {
                if (k > 0) await AreaDelay(player, IzaroLieutenants.RiseInterval);
                var l = order[k];
                if (arena.Over || !here()) return;
                await BroadcastIzaro(player, [.. LiftState(player, l.Lift!.Value.Id, l.Lift.Value.At, IzaroFights.Raising),
                    .. InstanceEntities.TransitionableUpdate(l.Id, l.Transitionable, LieutenantRaising),
                    .. InstanceProtocol.AnimationUpdate(l.Id, 0, LieutenantRaise(l), 1)], $"0x02bc {l.Effect.Id} 0x{l.Id:x} rises");
                _ = IzaroLieutenantRisen(player, l, here);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's lieutenants stopped: {ServerLog.Describe(ex)}"); }
    }

    // Up, it fights, even once Izaro has left (as the gargoyles).
    static async Task IzaroLieutenantRisen(Player player, LieutenantSlot l, Func<bool> here)
    {
        try
        {
            await AreaDelay(player, IzaroStatues.RiseSeconds);
            if (!here()) return;
            await BroadcastIzaro(player, [.. LiftState(player, l.Lift!.Value.Id, l.Lift.Value.At, IzaroFights.Raised),
                .. InstanceEntities.TransitionableUpdate(l.Id, l.Transitionable, LieutenantRaised)], $"0x02bc {l.Effect.Id} 0x{l.Id:x} up");
            WakeIzaroLieutenant(player, l, 0, here);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's lieutenant {l.Effect.Id} stopped: {ServerLog.Describe(ex)}"); }
    }

    // The earlier trials' lieutenants: their alcoves' railings lower, their buffs go on Izaro and they come out.
    static async Task ReleaseIzaroLieutenants(Player player, IzaroArena arena,
        Func<bool> here)
    {
        var carried = arena.Lieutenants.Where(l => l.Carried is not null).ToList();
        foreach (uint railing in carried.Select(l => l.Railing).OfType<uint>().Distinct())
            await LowerIzaroRailing(player, railing);
        foreach (var l in carried)
        {
            ushort buff;
            if (LieutenantDead(player, l)) continue;
            l.Buff = buff = player.NextBuff++;
            UpdateIzaroStats(arena);
            player.Area.Buffs.Set(arena.Izaro, new(l.Effect.Buff, l.Id));
            WakeIzaroLieutenant(player, l, IzaroFights.RailingSeconds, here);
        }
    }

    // While he fights: a returning lieutenant killed takes its buff off Izaro; when the last of the arena's own dies he says so.
    static async Task WatchIzaroLieutenants(Player player, IzaroArena arena,
        Func<bool> here)
    {
        try
        {
            bool said = false;
            while (here())
            {
                List<(LieutenantSlot L, ushort Buff)> gone = [];
                bool allDead = false;
                if (arena.Over) return;
                foreach (var l in arena.Lieutenants.Where(l => l.Buff != 0 && LieutenantDead(player, l)))
                {
                    gone.Add((l, l.Buff));
                    l.Buff = 0;
                }
                if (gone.Count > 0) UpdateIzaroStats(arena);
                var own = arena.Lieutenants.Where(l => l.Carried is null).ToList();
                if (!said && own.Count > 0 && own.All(l => LieutenantDead(player, l))) allDead = said = true;
                foreach (var (l, _) in gone) player.Area.Buffs.Clear(arena.Izaro, l.Effect.Buff, l.Id);
                if (allDead) await IzaroSays(player, arena.Izaro, IzaroLieutenants.AllDeadLine);
                await AreaDelay(player, 0.2);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's lieutenants' watch stopped: {ServerLog.Describe(ex)}"); }
    }
}
