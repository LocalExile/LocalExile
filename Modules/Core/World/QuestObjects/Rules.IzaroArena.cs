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
        public bool Over, AllGargoylesDeadSaid, AllPortalsDeadSaid, AllFontsDeadSaid;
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
        // Alcove carried monsters placed for this arena, so an abandoned attempt can re-stage them cleanly behind raised railings.
        public readonly List<(IzaroEffects.Effect Effect, AreaPopulation.RoomObject At, string CarriedId, uint Railing)> CarriedSpawns = [];
    }

    internal static bool LethalTrinket(Player player, SpawnedMonster monster)
    {
        if (!IzaroArenas.TryGetValue(player, out var arena) || arena.Over) return false;
        int row = arena.Lieutenants.Any(s => s.Monster == monster) ? 0
            : arena.Gargoyles.Any(s => s.Monster == monster) ? 1
            : arena.Portals.Any(s => s.Monster == monster) ? 7 : -1;
        if (row >= 0) return LabyrinthDay.ChangeTrinket(player.Character.Name, row, false);
        if (arena.Idols.FirstOrDefault(s => s.Monster == monster) is { Up: true } idol
            && LabyrinthDay.ChangeTrinket(player.Character.Name, 5, false)) idol.Frozen = true;
        return false;
    }

    static readonly ConditionalWeakTable<Player, IzaroArena> IzaroArenas = new();

    // The arena's small elevators (lowered), its mechanic on them, and what the run's earlier trials left: in the arena's
    // alcoves (by the trial that left it: the first alcove from the top of the map for the first trial) and on the ledges
    // of the room before it (the right one, largest x, for the first trial: the original, live).
    static async Task<IzaroArena> PlaceIzaroMechanics(Player player,
        IzaroFights.Trial trial, List<AreaPopulation.RoomObject> all, List<(uint Id, AreaPopulation.RoomObject At)> railings, bool beaten,
        IzaroInstanceObjects shared, bool startTrial)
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
            await global::Game.Private(player, () => global::Game.SendWorldCreate(player, lift,
                () => InstanceEntities.CreateObject(lift, InstanceEntities.ObjectTypeHash(at.Type),
                    IzaroFights.Blob(at.Type, at.Model, at.X, at.Y, at.Angle, IzaroFights.Lowered)),
                $"0x02bb small elevator 0x{lift:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false));
            arena.Lifts.Add((lift, at));
        }
        if (!beaten && IzaroEffects.InArena(trial, IzaroStatues.Mechanic)) await PlaceIzaroStatues(player, arena, shared);
        if (!beaten && IzaroEffects.InArena(trial, IzaroGargoyles.Mechanic)) await PlaceIzaroGargoyles(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroPortals.Mechanic)) await PlaceIzaroPortals(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroChronos.Mechanic)) await PlaceIzaroIdols(player, arena);
        if (!beaten && IzaroEffects.InArena(trial, IzaroLieutenants.Mechanic)) await PlaceIzaroLieutenants(player, arena);
        if (!beaten && startTrial && trial.Tier == 2 && IzaroEffects.InArena(trial, IzaroElemental))
            await PlaceIzaroEssences(player, arena);
        if (!beaten && startTrial && IzaroEffects.InArena(trial, IzaroFonts))
            await PlaceIzaroFonts(player, arena);
        await PlaceIzaroCarried(player, arena, all, beaten, startTrial);
        return arena;
    }

    // What the run's earlier trials left, where the room brings it back (its "…2" secret).
    static async Task PlaceIzaroCarried(Player player, IzaroArena arena,
        List<AreaPopulation.RoomObject> all, bool beaten, bool startTrial)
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
                    await global::Game.Private(player, () => global::Game.SendWorldCreate(player, doodad,
                        () => InstanceEntities.CreateObject(doodad, InstanceEntities.ObjectTypeHash(effect.Type),
                            IzaroStatues.Blob(effect, at.X, at.Y, at.Angle, IzaroStatues.DoodadOn)),
                        $"0x02bb {effect.Id} 0x{doodad:x} at ({at.X}, {at.Y}), left by trial {from}", wake: true, awaitBirth: false));
                }
                if (inAlcove is not null) arena.Returned.Add((effect, 0));
            }
            else if (effect.Mechanic == IzaroGargoyles.Mechanic)
            {
                if (inAlcove is { } at && await SpawnIzaroGargoyle(player, effect, at, id, alcove.Railing) is { } slot)
                {
                    arena.Gargoyles.Add(slot);
                    arena.CarriedSpawns.Add((effect, at, id, alcove.Railing));
                }
                if (onLedge is { } ledge) await SpawnIzaroGargoyle(player, effect, ledge, id, null);
            }
            else if (effect.Mechanic == IzaroPortals.Mechanic)
            {
                if (inAlcove is { } at && await SpawnIzaroPortal(player, effect, at) is { } slot)
                {
                    (slot.Carried, slot.Railing) = (id, alcove.Railing);
                    arena.Portals.Add(slot);
                    arena.CarriedSpawns.Add((effect, at, id, alcove.Railing));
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
                    arena.CarriedSpawns.Add((effect, at, id, alcove.Railing));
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
                    arena.CarriedSpawns.Add((effect, at, id, alcove.Railing));
                }
                if (onLedge is { } ledge) await SpawnIzaroLieutenant(player, effect, ledge);
            }
            else if (effect.Mechanic == IzaroElemental && startTrial)
            {
                if (inAlcove is { } at && await SpawnIzaroEssence(player, effect, at, id) is { } slot)
                {
                    slot.Railing = alcove.Railing;
                    arena.Essences.Add(slot);
                    arena.CarriedSpawns.Add((effect, at, id, alcove.Railing));
                }
                if (onLedge is { } ledge) await SpawnIzaroEssence(player, effect, ledge, id);
            }
            else if (effect.Mechanic == IzaroFonts)
            {
                // Returned fonts are indestructible alcove/ledge doodads behind raised railings.
                if (inAlcove is { } at && await PlaceReturnedIzaroFont(player, effect, at, from) is { } font && startTrial)
                    arena.Fonts.Add(font);
                if (onLedge is { } ledge) await PlaceReturnedIzaroFont(player, effect, ledge, from);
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
        if (arena.Fonts.Any(f => f.Monster is not null)) _ = RaiseIzaroFonts(player, arena, here);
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
        await ReleaseIzaroFonts(player, arena, here);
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
            .Concat(arena.Essences.Where(e => e.Bonded || e.ReturnedActive).Select(e => e.Effect))
            .Concat(arena.Fonts.Where(f => f.Buff != 0).Select(f => f.Effect)).ToList();
        boss.EncounterStats = on.Count == 0 ? null : IzaroEffects.Sum(on);
    }

    // The trial ends: what of the arena's mechanic is still on stays on Izaro for the run's later trials (the earlier
    // trials' gargoyles killed here are gone), the risen statues and idols go down with their elevators. His line after the end
    // line: the arena's mechanic's (IzaroFinish…), or null.
    static async Task<string?> EndIzaroMechanics(Player player, IzaroArena? explicitArena = null)
    {
        var arena = explicitArena ?? (IzaroArenas.TryGetValue(player, out var found) ? found : null);
        if (arena is null) return null;
        string? finish = null;
        List<StatueSlot> risen;
        List<IdolSlot> idolsUp;
        if (arena.Over) return null;
        arena.Over = true;
        var trial = arena.Trial;
        var statues = arena.Statues.Where(s => s.Carried).Select(s => s.Statue).ToList();
        var gargoyles = arena.Gargoyles.Where(g => g.Carried is null && !GargoyleDead(player, g)).Select(g => g.Effect).ToList();
        var killed = arena.Gargoyles.Where(g => g.Carried is not null && GargoyleDead(player, g)).Select(g => g.Carried!)
            .Concat(arena.Lieutenants.Where(l => l.Carried is not null && LieutenantDead(player, l)).Select(l => l.Carried!))
            .Concat(arena.Essences.Where(e => e.Carried is not null && EssenceDead(player, e)).Select(e => e.Carried!)).ToList();
        var portals = arena.Portals.Where(p => p.Carried is null && !PortalDead(player, p)).Select(p => p.Effect).ToList();
        var idols = arena.Idols.Where(i => i.Carried is null && IdolLeft(i)).Select(i => i.Effect).ToList();
        var lieutenants = arena.Lieutenants.Where(l => l.Carried is null && !LieutenantDead(player, l)).Select(l => l.Effect).ToList();
        var essences = arena.Essences.Where(e => e.Carried is null && (e.Bonded || !EssenceDead(player, e)))
            .Select(e => e.Effect);
        var fonts = arena.Fonts.Where(f => f.Monster is not null && !IzaroFontDestroyed(player, f)).Select(f => f.Effect).ToList();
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
        else if (arena.Fonts.Any(f => f.Monster is not null)) finish = IzaroFontsFinishLine(fonts.Count);
        risen = [.. arena.Statues.Where(s => s.State is IzaroStatues.On or IzaroStatues.Off)];
        foreach (var s in risen) s.State = IzaroStatues.Lowering;
        idolsUp = [.. arena.Idols.Where(i => i.Carried is null && i.Lift is not null && i.Up)];
        await LowerIzaroStatues(player, risen);
        await LowerIzaroIdols(player, idolsUp);
        await LowerIzaroFonts(player, [.. arena.Fonts.Where(f => f.Monster is not null)]);
        return finish;
    }

    static async Task RetireIzaroMonster(Player player, uint id, SpawnedMonster? monster)
    {
        if (id == 0) return;
        bool had = player.Area.Monsters.TryGetValue(id, out var current);
        var m = current ?? monster;
        if (m is not null)
        {
            m.Dead = true;
            m.Life = 0;
            m.ActionGeneration++;
            m.NoRewards = true;
        }
        player.Area.Monsters.Remove(id);
        player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        if (had)
            await BroadcastIzaroRemoval(player, id, null);
    }

    // An attempt was abandoned (player died, left the arena, or disconnected during the rise): reset/lower active
    // mechanics, retire spawned mechanic monsters and guardians, raise alcove railings, and re-stage fresh mechanics
    // when a live player remains in the instance so retrying the trial starts cleanly.
    static async Task ResetIzaroMechanicsOnAbandon(Player player, IzaroArena arena)
    {
        uint izaro = arena.Izaro;
        foreach (var s in arena.Statues)
        {
            s.Generation++;
            if (s.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, s.Statue.Buff, s.Id);
            s.Buff = 0;
            if (s.State != IzaroStatues.Lowered)
            {
                s.State = IzaroStatues.Lowered;
                await BroadcastIzaroRecord(player, s.Id,
                    InstanceEntities.TransitionableUpdate(s.Id, IzaroStatues.StatueTransitionable, IzaroStatues.Lowered), null);
                await SendLiftState(player, s.Lift, s.At, IzaroFights.Down, null);
            }
        }
        for (int i = 0; i < arena.Returned.Count; i++)
        {
            var (effect, buff) = arena.Returned[i];
            if (buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, effect.Buff, izaro);
            arena.Returned[i] = (effect, 0);
        }
        foreach (var g in arena.Gargoyles)
        {
            if (g.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, g.Effect.Buff, g.Id);
            await RetireIzaroMonster(player, g.Id, g.Monster);
            if (g.Lift is { } l) await SendLiftState(player, l.Id, l.At, IzaroFights.Down, null);
        }
        arena.Gargoyles.Clear();
        arena.AllGargoylesDeadSaid = false;
        foreach (var p in arena.Portals)
        {
            if (p.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, p.Effect.Buff, p.Id);
            foreach (var (sid, sm) in player.Area.Monsters.Where(kv => kv.Value.SummonerId == p.Id).ToList())
                await RetireIzaroMonster(player, sid, sm);
            await RetireIzaroMonster(player, p.Id, p.Monster);
            if (p.Lift is { } l) await SendLiftState(player, l.Id, l.At, IzaroFights.Down, null);
        }
        arena.Portals.Clear();
        arena.AllPortalsDeadSaid = false;
        foreach (var i in arena.Idols)
        {
            i.Up = false;
            i.Monster.ActionGeneration++;
            if (i.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, i.Effect.Buff, i.Id);
            await BroadcastIzaroRecord(player, i.Id, InstanceProtocol.ActionEnded(i.Id), null);
            await RetireIzaroMonster(player, i.Id, i.Monster);
            if (i.Lift is { } l) await SendLiftState(player, l.Id, l.At, IzaroFights.Down, null);
        }
        arena.Idols.Clear();
        foreach (var l in arena.Lieutenants)
        {
            if (l.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, l.Effect.Buff, l.Id);
            await RetireIzaroMonster(player, l.Id, l.Monster);
            if (l.Lift is { } lift) await SendLiftState(player, lift.Id, lift.At, IzaroFights.Down, null);
        }
        arena.Lieutenants.Clear();
        foreach (var essence in arena.Essences)
        {
            if (izaro != 0 && essence.Bonded)
                player.Area.Buffs.Clear(izaro, essence.Effect.Buff, izaro);
            if (izaro != 0 && essence.ReturnedActive)
                player.Area.Buffs.Clear(izaro, essence.Effect.Buff, essence.Id);
            await RetireIzaroMonster(player, essence.Id, essence.Monster);
            if (essence.Lift is { } lift) await SendLiftState(player, lift.Id, lift.At, IzaroFights.Down, null);
        }
        arena.Essences.Clear();
        foreach (var font in arena.Fonts)
        {
            if (font.Buff != 0 && izaro != 0)
                player.Area.Buffs.Clear(izaro, font.Effect.Buff, font.Id);
            font.Buff = 0;
            font.Up = false;
        }
        var ownFonts = arena.Fonts.Where(f => f.Monster is not null).ToArray();
        foreach (var font in ownFonts)
        {
            await RetireIzaroMonster(player, font.Id, font.Monster);
            if (font.Lift is { } lift) await SendLiftState(player, lift.Id, lift.At, IzaroFights.Down, null);
            arena.Fonts.Remove(font);
        }
        arena.AllFontsDeadSaid = false;
        foreach (var (gid, gm) in player.Area.Monsters.Where(kv => kv.Value.Variety?.Id == IzaroGoddess.Guardian).ToList())
            await RetireIzaroMonster(player, gid, gm);
        foreach (var (railingId, at) in arena.Railings)
        {
            await BroadcastIzaroRecord(player, railingId,
                InstanceEntities.TransitionableUpdate(railingId, IzaroFights.TransitionableIndex, IzaroFights.RailingUp), null);
            await BroadcastIzaroRecord(player, railingId, InstanceEntities.BlockageUpdate(railingId, true), null);
            CloseIzaroDoor(player, railingId, at);
        }
        arena.Izaro = 0;
        arena.Boss = null;
        if (global::Game.LiveAreaPlayer(player, player.Instance) is not { } live) return;
        if (IzaroEffects.InArena(arena.Trial, IzaroGargoyles.Mechanic)) await PlaceIzaroGargoyles(live, arena);
        if (IzaroEffects.InArena(arena.Trial, IzaroPortals.Mechanic)) await PlaceIzaroPortals(live, arena);
        if (IzaroEffects.InArena(arena.Trial, IzaroChronos.Mechanic)) await PlaceIzaroIdols(live, arena);
        if (IzaroEffects.InArena(arena.Trial, IzaroLieutenants.Mechanic)) await PlaceIzaroLieutenants(live, arena);
        if (arena.Trial.Tier == 2 && IzaroEffects.InArena(arena.Trial, IzaroElemental))
            await PlaceIzaroEssences(live, arena);
        if (IzaroEffects.InArena(arena.Trial, IzaroFonts)) await PlaceIzaroFonts(live, arena);
        foreach (var (effect, at, carriedId, railing) in arena.CarriedSpawns)
        {
            if (effect.Mechanic == IzaroGargoyles.Mechanic)
            {
                if (await SpawnIzaroGargoyle(live, effect, at, carriedId, railing) is { } slot)
                    arena.Gargoyles.Add(slot);
            }
            else if (effect.Mechanic == IzaroPortals.Mechanic)
            {
                if (await SpawnIzaroPortal(live, effect, at) is { } slot)
                {
                    (slot.Carried, slot.Railing) = (carriedId, railing);
                    arena.Portals.Add(slot);
                }
            }
            else if (effect.Mechanic == IzaroChronos.Mechanic)
            {
                if (await SpawnIzaroIdol(live, effect, at) is { } slot)
                {
                    slot.Carried = carriedId;
                    arena.Idols.Add(slot);
                }
            }
            else if (effect.Mechanic == IzaroElemental)
            {
                if (await SpawnIzaroEssence(live, effect, at, carriedId) is { } slot)
                {
                    slot.Railing = railing;
                    arena.Essences.Add(slot);
                }
            }
            else if (effect.Mechanic == IzaroLieutenants.Mechanic)
            {
                if (await SpawnIzaroLieutenant(live, effect, at) is { } slot)
                {
                    (slot.Carried, slot.Railing) = (carriedId, railing);
                    arena.Lieutenants.Add(slot);
                }
            }
        }
    }
}
