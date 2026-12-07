using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

static partial class QuestobjectsRules
{
    // The mechanics of Izaro's arena on a connection (IzaroStatues, IzaroGargoyles): the small elevators, the alcoves'
    // railings, the arena's own mechanic and what the run's earlier trials left (IzaroCarried), with Izaro once he fights.
    // Kept per connection (a module reload drops it).
    sealed class IzaroArena(IzaroFights.Trial trial)
    {
        public readonly IzaroFights.Trial Trial = trial;
        public uint Izaro;
        public SpawnedMonster? Boss;
        // The Goddess of Justice on his back (IzaroGoddess).
        public uint Goddess;
        public SpawnedMonster? GoddessMonster;
        public bool Over, AllGargoylesDeadSaid, AllPortalsDeadSaid;
        // Izaro's elevator: what rises on the small elevators faces it (the original, live).
        public AreaPopulation.RoomObject? Centre;
        public readonly List<(uint Id, AreaPopulation.RoomObject At)> Lifts = [], Railings = [];
        public readonly List<StatueSlot> Statues = [];
        public readonly List<GargoyleSlot> Gargoyles = [];
        public readonly List<PortalSlot> Portals = [];
        public readonly List<IdolSlot> Idols = [];
        public readonly List<LieutenantSlot> Lieutenants = [];
        public readonly List<EssenceSlot> Essences = [];
        public readonly List<IzaroFont> Fonts = [];
        // The statues an earlier trial left on: their "…2" effects, with the buff on Izaro.
        public readonly List<(IzaroEffects.Effect Effect, ushort Buff)> Returned = [];
    }

    static readonly ConditionalWeakTable<Player, IzaroArena> IzaroArenas = new();

    // The arena's small elevators (lowered), its mechanic on them, and what the run's earlier trials left: in the arena's
    // alcoves (by the trial that left it: the first alcove from the top of the map for the first trial) and on the ledges
    // of the room before it (the right one, largest x, for the first trial: the original, live).
    static async Task<IzaroArena> PlaceIzaroMechanics(Player player,
        IzaroFights.Trial trial, List<AreaPopulation.RoomObject> all, List<(uint Id, AreaPopulation.RoomObject At)> railings, bool beaten,
        IzaroInstanceObjects shared)
    {
        var arena = new IzaroArena(trial);
        arena.Railings.AddRange(railings);
        arena.Centre = all.FirstOrDefault(o => o.Type == IzaroFights.Elevator);
        IzaroArenas.AddOrUpdate(player, arena);
        var smallLifts = all.Where(o => o.Type == IzaroStatues.SmallElevator).ToList();
        for (int i = 0; i < smallLifts.Count; i++)
        {
            var at = smallLifts[i];
            uint lift;
            lock (shared.Sync) lift = SharedIzaroId(shared.SmallLifts, i, player);
            await Send(player, [.. InstanceEntities.CreateObject(lift, InstanceEntities.ObjectTypeHash(at.Type),
                IzaroFights.Blob(at.Type, at.Model, at.X, at.Y, at.Angle, IzaroFights.Lowered)), .. InstanceProtocol.EnterWakeZone(lift)],
                $"0x02bb small elevator 0x{lift:x} at ({at.X}, {at.Y})");
            arena.Lifts.Add((lift, at));
        }
        if (!beaten && IzaroEffects.InArena(trial, IzaroStatues.Mechanic)) await PlaceIzaroStatues(player, arena, shared);
        if (!beaten && IzaroEffects.InArena(trial, IzaroGargoyles.Mechanic)) await PlaceIzaroGargoyles(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroPortals.Mechanic)) await PlaceIzaroPortals(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroChronos.Mechanic)) await PlaceIzaroIdols(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroLieutenants.Mechanic)) await PlaceIzaroLieutenants(player, arena);
        if (!beaten && arena.Trial.Tier == 2 && IzaroEffects.InArena(trial, IzaroElemental))
            await PlaceIzaroEssences(player, arena);
        if (!beaten && arena.Trial.Tier == 2 && IzaroEffects.InArena(trial, IzaroFonts))
            await PlaceIzaroFonts(player, arena);
        await PlaceIzaroCarried(player, arena, all, beaten);
        return arena;
    }

    // What the run's earlier trials left, where the room brings it back (its "…2" secret).
    static async Task PlaceIzaroCarried(Player player, IzaroArena arena,
        List<AreaPopulation.RoomObject> all, bool beaten)
    {
        if (player.Character.Name is not { Length: > 0 } character) return;
        var carried = LabyrinthDay.Carried(character).Where(c => c.Trial < arena.Trial.Number).ToList();
        if (carried.Count == 0) return;
        // The alcoves: each railing with the markers nearest it, top of the map (least y) first.
        var markers = all.Where(o => o.Type == IzaroFights.Marker).ToList();
        var alcoves = arena.Railings.OrderBy(r => r.At.Y).Select(r => (Railing: r.Id, Markers: markers
            .Where(m => arena.Railings.MinBy(o => Distance(o.At, m)).Id == r.Id).ToList())).ToList();
        // The ledges: the room's entry markers in threes, right (largest x) first.
        var ledges = new List<List<AreaPopulation.RoomObject>>();
        foreach (var m in all.Where(o => o.Type == IzaroFights.LedgeMarker))
            if (ledges.FirstOrDefault(l => Distance(l[0], m) <= 40) is { } near) near.Add(m);
            else ledges.Add([m]);
        ledges = [.. ledges.OrderByDescending(l => l.Average(m => m.X))];
        int placed = 0;
        foreach (var (id, from) in carried.OrderBy(c => c.Trial))
        {
            if (IzaroEffects.ReturningOf(id) is not { } effect || !IzaroEffects.Returns(arena.Trial, effect.Mechanic)) continue;
            var alcove = beaten ? default : alcoves.ElementAtOrDefault(from - 1);
            var inAlcove = alcove.Markers?.ElementAtOrDefault(effect.Element);
            var onLedge = ledges.ElementAtOrDefault(from - 1)?.ElementAtOrDefault(effect.Element);
            if (effect.Mechanic == IzaroStatues.Mechanic)
            {
                foreach (var at in new[] { inAlcove, onLedge }.OfType<AreaPopulation.RoomObject>())
                {
                    uint doodad = player.TakeObjectId();
                    await Send(player, [.. InstanceEntities.CreateObject(doodad, InstanceEntities.ObjectTypeHash(effect.Type),
                        IzaroStatues.Blob(effect, at.X, at.Y, at.Angle, IzaroStatues.DoodadOn)), .. InstanceProtocol.EnterWakeZone(doodad)],
                        $"0x02bb {effect.Id} 0x{doodad:x} at ({at.X}, {at.Y}), left by trial {from}");
                }
                if (inAlcove is not null) arena.Returned.Add((effect, 0));
            }
            else if (effect.Mechanic == IzaroGargoyles.Mechanic)
            {
                if (inAlcove is { } at && await SpawnIzaroGargoyle(player, effect, at, id, alcove.Railing) is { } slot)
                    arena.Gargoyles.Add(slot);
                if (onLedge is { } ledge) await SpawnIzaroGargoyle(player, effect, ledge, id, null);
            }
            else if (effect.Mechanic == IzaroPortals.Mechanic)
            {
                if (inAlcove is { } at && await SpawnIzaroPortal(player, effect, at) is { } slot)
                {
                    (slot.Carried, slot.Railing) = (id, alcove.Railing);
                    arena.Portals.Add(slot);
                }
                if (onLedge is { } ledge) await SpawnIzaroPortal(player, effect, ledge);
            }
            else if (effect.Mechanic == IzaroChronos.Mechanic)
            {
                // An idol stands in its alcove behind the railing (it does not move) and casts from there.
                if (!beaten && inAlcove is { } at && await SpawnIzaroIdol(player, effect, at) is { } slot)
                {
                    slot.Carried = id;
                    arena.Idols.Add(slot);
                }
                if (onLedge is { } ledge) await SpawnIzaroIdol(player, effect, ledge);
            }
            else if (effect.Mechanic == IzaroLieutenants.Mechanic)
            {
                // In its alcove until the railing lowers; the one on the ledge only stands there (as a ledge's gargoyle).
                if (!beaten && inAlcove is { } at && await SpawnIzaroLieutenant(player, effect, at) is { } slot)
                {
                    (slot.Carried, slot.Railing) = (id, alcove.Railing);
                    arena.Lieutenants.Add(slot);
                }
                if (onLedge is { } ledge) await SpawnIzaroLieutenant(player, effect, ledge);
            }
            else if (effect.Mechanic == IzaroElemental)
            {
                if (inAlcove is { } at && await SpawnIzaroEssence(player, effect, at, id) is { } slot)
                {
                    slot.Railing = alcove.Railing;
                    arena.Essences.Add(slot);
                }
                if (onLedge is { } ledge) await SpawnIzaroEssence(player, effect, ledge, id);
            }
            else if (effect.Mechanic == IzaroFonts)
            {
                if (inAlcove is { } at && await PlaceReturnedIzaroFont(player, effect, at) is { } font)
                {
                    font.Railing = alcove.Railing;
                    arena.Fonts.Add(font);
                }
                if (onLedge is { } ledge) await PlaceReturnedIzaroFont(player, effect, ledge);
            }
            placed++;
        }
        if (placed > 0) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's trial {arena.Trial.Number}: {placed} thing(s) the earlier trials left");
    }

    // A small elevator's place with the angle towards Izaro's elevator.
    static AreaPopulation.RoomObject FacingCentre(IzaroArena arena, AreaPopulation.RoomObject at) => arena.Centre is { } centre
        ? at with { Angle = (float)Math.Atan2(centre.X - at.X, at.Y - centre.Y) } : at;

    static double Distance(AreaPopulation.RoomObject a, AreaPopulation.RoomObject b) =>
        Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    // Izaro rises: the arena's gargoyles rise with him, and its first statue or portal (the original, live).
    static void RiseIzaroMechanics(Player player, IzaroArena arena,
        uint izaro, SpawnedMonster boss, Func<bool> here)
    {
        arena.Izaro = izaro;
        arena.Boss = boss;
        if (arena.Gargoyles.Any(g => g.Carried is null)) _ = RaiseIzaroGargoyles(player, arena, here);
        if (arena.Statues.Count > 0) _ = RaiseIzaroStatues(player, arena, here);
        if (arena.Portals.Any(p => p.Carried is null)) _ = RaiseIzaroPortals(player, arena, here);
        if (arena.Idols.Any(i => i.Carried is null)) _ = RaiseIzaroIdols(player, arena, here);
        if (arena.Lieutenants.Any(l => l.Carried is null)) _ = RaiseIzaroLieutenants(player, arena, here);
    }

    // Izaro fights: the earlier trials' statues' buffs go on him, their gargoyles come out and their portals open up.
    static async Task StartIzaroMechanics(Player player, IzaroArena arena,
        uint izaro, SpawnedMonster boss, Func<bool> here)
    {
        arena.Izaro = izaro;
        arena.Boss = boss;
        for (int i = 0; i < arena.Returned.Count; i++)
        {
            ushort buff;
            buff = player.NextBuff++;
            arena.Returned[i] = (arena.Returned[i].Effect, buff);
            player.Area.Buffs.Set(izaro, new(arena.Returned[i].Effect.Buff, izaro));
        }
        UpdateIzaroStats(arena);
        await ReleaseIzaroGargoyles(player, arena, here);
        await ReleaseIzaroPortals(player, arena, here);
        await ReleaseIzaroIdols(player, arena, here);
        await ReleaseIzaroLieutenants(player, arena, here);
        if (arena.Essences.Count > 0) _ = RunIzaroEssences(player, arena, here);
        if (arena.Fonts.Count > 0) _ = RunIzaroFonts(player, arena, here);
        if (arena.GoddessMonster is { } goddess)
            _ = GoddessOfJustice.Run(player, arena.Goddess, goddess, boss, () => here() && !arena.Over);
        _ = RunIzaroGuardians(player, arena, here);
        if (arena.Gargoyles.Count > 0) _ = WatchIzaroGargoyles(player, arena, here);
        if (arena.Lieutenants.Count > 0) _ = WatchIzaroLieutenants(player, arena, here);
    }

    // What is on Izaro as his encounter stats: the statues on and the earlier trials', the gargoyles giving their buff.
    // In the area's frame.
    static void UpdateIzaroStats(IzaroArena arena)
    {
        if (arena.Boss is not { } boss) return;
        var on = arena.Statues.Where(s => s.State == IzaroStatues.On).Select(s => s.Statue)
            .Concat(arena.Returned.Select(r => r.Effect))
            .Concat(arena.Gargoyles.Where(g => g.Buff != 0).Select(g => g.Effect))
            .Concat(arena.Portals.Where(p => p.Buff != 0).Select(p => p.Effect))
            .Concat(arena.Idols.Where(i => i.Buff != 0).Select(i => i.Effect))
            .Concat(arena.Lieutenants.Where(l => l.Buff != 0).Select(l => l.Effect))
            .Concat(arena.Essences.Where(e => e.Bonded || e.ReturnedActive).Select(e => e.Effect)).ToList();
        boss.EncounterStats = on.Count == 0 ? null : IzaroEffects.Sum(on);
    }

    // The trial ends: what of the arena's mechanic is still on stays on Izaro for the run's later trials (the earlier
    // trials' gargoyles killed here are gone), the risen statues and idols go down with their elevators. His line after the end
    // line: the arena's mechanic's (IzaroFinish…), or null.
    static async Task<string?> EndIzaroMechanics(Player player)
    {
        if (!IzaroArenas.TryGetValue(player, out var arena)) return null;
        string? finish = null;
        List<StatueSlot> risen;
        List<IdolSlot> idolsUp;
        if (arena.Over) return null;
        arena.Over = true;
        var trial = arena.Trial;
        var statues = arena.Statues.Where(s => s.Carried).Select(s => s.Statue).ToList();
        var gargoyles = arena.Gargoyles.Where(g => g.Carried is null && !GargoyleDead(player, g)).Select(g => g.Effect).ToList();
        var killed = arena.Gargoyles.Where(g => g.Carried is not null && GargoyleDead(player, g)).Select(g => g.Carried!)
            .Concat(arena.Lieutenants.Where(l => l.Carried is not null && LieutenantDead(player, l)).Select(l => l.Carried!)).ToList();
        var portals = arena.Portals.Where(p => p.Carried is null && !PortalDead(player, p)).Select(p => p.Effect).ToList();
        var idols = arena.Idols.Where(i => i.Carried is null && IdolLeft(i)).Select(i => i.Effect).ToList();
        var lieutenants = arena.Lieutenants.Where(l => l.Carried is null && !LieutenantDead(player, l)).Select(l => l.Effect).ToList();
        var essences = arena.Essences.Where(e => e.Carried is null && (e.Bonded || !EssenceDead(player, e))).Select(e => e.Effect);
        var fonts = arena.Fonts.Where(f => f.Monster is not null && !IzaroFontDestroyed(player, f)).Select(f => f.Effect);
        var left = statues.Concat(gargoyles).Concat(portals).Concat(idols).Concat(lieutenants).Concat(essences).Concat(fonts)
            .Select(e => e.Id).ToList();
        if (player.Character.Name is { Length: > 0 } character)
        {
            if (!trial.Last && left.Count > 0) LabyrinthDay.Carry(character, trial.Number, left);
            if (killed.Count > 0) LabyrinthDay.Uncarry(character, killed);
        }
        if (left.Count > 0) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's trial {trial.Number} left on him: {string.Join(", ", left)}");
        if (arena.Statues.Count > 0) finish = IzaroStatues.FinishLine(statues);
        else if (arena.Gargoyles.Any(g => g.Carried is null)) finish = IzaroGargoyles.FinishLine(gargoyles.Count);
        else if (arena.Portals.Any(p => p.Carried is null)) finish = IzaroPortals.FinishLine(portals.Count);
        else if (arena.Idols.Any(i => i.Carried is null)) finish = IzaroChronos.FinishLine(idols.Count);
        else if (arena.Lieutenants.Any(l => l.Carried is null)) finish = IzaroLieutenants.FinishLine(lieutenants.Count);
        risen = [.. arena.Statues.Where(s => s.State is IzaroStatues.On or IzaroStatues.Off)];
        foreach (var s in risen) s.State = IzaroStatues.Lowering;
        idolsUp = [.. arena.Idols.Where(i => i.Carried is null && i.Lift is not null && i.Up)];
        await LowerIzaroStatues(player, risen);
        await LowerIzaroIdols(player, idolsUp);
        return finish;
    }
}
