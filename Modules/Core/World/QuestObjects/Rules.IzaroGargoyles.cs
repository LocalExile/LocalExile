using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

static partial class QuestobjectsRules
{
    // A gargoyle of Izaro's (IzaroGargoyles): the arena's own, on a small elevator, or one an earlier trial left (Carried:
    // the effect it was left as), in an alcove behind Railing. It takes no hits and does not move until it awakens (or
    // comes out of the alcove); its buff is on Izaro while Buff is set.
    sealed class GargoyleSlot(IzaroEffects.Effect effect, uint id, SpawnedMonster monster, byte transitionable, double awakenSeconds)
    {
        public readonly IzaroEffects.Effect Effect = effect;
        public readonly uint Id = id;
        public readonly SpawnedMonster Monster = monster;
        public readonly byte Transitionable = transitionable;
        public readonly double AwakenSeconds = awakenSeconds;
        public (uint Id, AreaPopulation.RoomObject At)? Lift;
        public string? Carried;
        public uint? Railing;
        public ushort Buff;
    }

    // IzaroGargoyle.ot's Transitionable: 2 raising, 3 raised. Its on_transition_to_2 is the server's: the server plays
    // ascending_elevator (rig.amd clip 0, 10.7 s) with 0x1b2, or the client leaves it down in its hole (live 2026-11-08).
    const byte GargoyleRaising = 2, GargoyleRaised = 3;
    const uint AscendingClip = 0;

    // A statue gargoyle's damage taken (ours: "little", live).
    static readonly IReadOnlyDictionary<uint, int> Dormant = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = -90 };

    static bool GargoyleDead(Player player, GargoyleSlot g) =>
        g.Monster.Dead || g.Monster.Life == 0 || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(g.Id), g.Monster);

    // The arena's gargoyles, one on each small elevator, down in its hole (a new one is in IzaroGargoyle.ot's state 5).
    static async Task PlaceIzaroGargoyles(Player player, IzaroArena arena)
    {
        var gargoyles = IzaroEffects.Of(IzaroGargoyles.Mechanic, arena.Trial.Tier, returning: false);
        for (int i = 0; i < Math.Min(gargoyles.Count, arena.Lifts.Count); i++)
            if (await SpawnIzaroGargoyle(player, gargoyles[i], FacingCentre(arena, arena.Lifts[i].At), null, null) is { } slot)
            {
                slot.Lift = arena.Lifts[i];
                arena.Gargoyles.Add(slot);
            }
    }

    // A gargoyle as a statue: out of the AI, never stunned, taking no hits until it is up (the original, live: what rises
    // can be hit only once it has risen), then little damage (live: little until its beam starts, all of it after; how
    // little is ours); one an earlier trial left takes none until it comes out (it is behind its railing). Not kept with
    // the instance (the arena places it again).
    static async Task<GargoyleSlot?> SpawnIzaroGargoyle(Player player,
        IzaroEffects.Effect effect, AreaPopulation.RoomObject at, string? carried, uint? railing)
    {
        if (Monsters.Find(effect.Variety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's gargoyle {effect.Id}: {effect.Variety} cannot be created");
            return null;
        }
        byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y, rotation: at.Angle,
            placement: MonsterPlacement.Established);
        if (player.Area.Monsters.GetValueOrDefault(id) is not { } m) return null;
        (m.BusyUntil, m.Aggro, m.EntranceGrace, m.SummonerId, m.ScriptHeld) = (double.PositiveInfinity, false, true, 0, true);
        m.StunImmuneUntil = double.PositiveInfinity;
        m.EncounterStats = Dormant;
        return new GargoyleSlot(effect, id, m, (byte)variety.ComponentsOrBase.ToList().IndexOf("Transitionable"), Emerges.Seconds(variety))
        {
            Carried = carried, Railing = railing,
        };
    }

    // A gargoyle wakes: its buff goes on Izaro and, once its rise has played (seconds), it fights.
    static async Task WakeIzaroGargoyle(Player player, IzaroArena arena,
        GargoyleSlot g, double seconds, string what)
    {
        ushort buff;
        if (GargoyleDead(player, g)) return;
        g.Buff = buff = player.NextBuff++;
        (g.Monster.BusyUntil, g.Monster.Aggro, g.Monster.EntranceGrace, g.Monster.ScriptHeld) = (AreaTime(player) + seconds, true, false, false);
        (g.Monster.EncounterStats, g.Monster.StunImmuneUntil) = (null, double.NegativeInfinity);
        UpdateIzaroStats(arena);
        player.Area.Buffs.Set(arena.Izaro, new(g.Effect.Buff, g.Id));
        Note($"Izaro 0x{arena.Izaro:x} has {g.Effect.Id}: gargoyle 0x{g.Id:x} {what}");
        await Task.CompletedTask;
    }

    // The earlier trials' gargoyles: their alcoves' railings lower, their buffs go on Izaro and they come out.
    static async Task ReleaseIzaroGargoyles(Player player, IzaroArena arena,
        Func<bool> here)
    {
        var carried = arena.Gargoyles.Where(g => g.Carried is not null).ToList();
        foreach (uint railing in carried.Select(g => g.Railing).OfType<uint>().Distinct())
            await LowerIzaroRailing(player, railing);
        foreach (var g in carried)
            await WakeIzaroGargoyle(player, arena, g, IzaroFights.RailingSeconds, "comes out of the alcove");
    }

    static async Task LowerIzaroRailing(Player player, uint railing)
    {
        await BroadcastIzaro(player, [.. InstanceEntities.TransitionableUpdate(railing, IzaroFights.TransitionableIndex, IzaroFights.RailingDown),
            .. InstanceEntities.BlockageUpdate(railing, false)], $"0x02bc alcove railing 0x{railing:x} lowers");
        OpenIzaroDoor(player, railing);
    }

    // The arena's gargoyles rise together with Izaro, stand, then one at a time a beam runs from it to Izaro (the Beam's
    // end follows its object, as the Soul Eater's line follows the player; the original's beam stays on him, live) and it
    // wakes.
    static async Task RaiseIzaroGargoyles(Player player, IzaroArena arena,
        Func<bool> here)
    {
        try
        {
            var own = arena.Gargoyles.Where(g => g.Lift is not null).ToList();
            List<byte> bytes = [];
            if (arena.Over || !here()) return;
            foreach (var g in own)
                bytes.AddRange([.. LiftState(player, g.Lift!.Value.Id, g.Lift.Value.At, IzaroFights.Raising),
                    .. InstanceEntities.TransitionableUpdate(g.Id, g.Transitionable, GargoyleRaising),
                    .. InstanceProtocol.AnimationUpdate(g.Id, 0, AscendingClip, 1)]);
            await BroadcastIzaro(player, [.. bytes], $"0x02bc Izaro's {own.Count} gargoyles rise");
            await AreaDelay(player, IzaroStatues.RiseSeconds);
            bytes = [];
            if (!here()) return;
            foreach (var g in own)
            {
                g.Monster.EntranceGrace = false;
                bytes.AddRange([.. LiftState(player, g.Lift!.Value.Id, g.Lift.Value.At, IzaroFights.Raised),
                    .. InstanceEntities.TransitionableUpdate(g.Id, g.Transitionable, GargoyleRaised)]);
            }
            await BroadcastIzaro(player, [.. bytes], "0x02bc Izaro's gargoyles up");
            await AreaDelay(player, IzaroGargoyles.StandSeconds);
            foreach (var g in own.OrderBy(_ => AreaRng(player).Next()))
            {
                uint beam;
                ushort awaken = 0;
                (int X, int Y) from, to;
                if (arena.Over || !here()) return;
                if (GargoyleDead(player, g)) continue;
                double now = AreaTime(player);
                from = g.Monster.Walk.Position(now);
                to = arena.Boss!.Walk.Position(now);
                g.Monster.EncounterStats = null;
                beam = player.TakeObjectId();
                if (IzaroGargoyles.AwakenBuff is not null) awaken = player.NextBuff++;
                // The Goddess casts the beam from her hands (her AwakenGargoyle, live); without her the server's beam runs from the
                // gargoyle to Izaro.
                uint goddessId = arena.Goddess;
                bool cast = arena.GoddessMonster is { } goddess
                    && await GoddessOfJustice.Awaken(player, goddessId, goddess, g.Id, from, IzaroGargoyles.BeamSeconds);
                List<byte> start = cast ? [] : [.. InstanceEntities.CreateObject(beam, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                    new BeamEffectObject(from.X, from.Y, g.Id, to.X * BeamEffectObject.WorldPerCell, to.Y * BeamEffectObject.WorldPerCell,
                        arena.Izaro, IzaroGargoyles.BeamRow, IzaroGargoyles.MouthBone).Blob()), .. InstanceProtocol.EnterWakeZone(beam)];
                if (IzaroGargoyles.AwakenBuff is ushort row) player.Area.Buffs.Set(g.Id, new(row, cast ? goddessId : arena.Izaro));
                await BroadcastIzaro(player, [.. start], cast ? $"0x01c1 gargoyle 0x{g.Id:x} ({g.Effect.Id}) awakening under the Goddess's beam"
                    : $"0x02bb beam 0x{beam:x} from gargoyle 0x{g.Id:x} ({g.Effect.Id}) to Izaro");
                // The beam runs its time, or until the gargoyle dies or Izaro leaves (live: it goes with the gargoyle).
                for (double waited = 0; waited < IzaroGargoyles.BeamSeconds; waited += 0.2)
                {
                    await AreaDelay(player, 0.2);
                    if (!here() || arena.Over || GargoyleDead(player, g)) break;
                }
                if (!here()) return;
                if (cast && arena.GoddessMonster is { } caster) await GoddessOfJustice.EndAwaken(player, goddessId, caster);
                List<byte> end = cast ? [] : [.. InstanceProtocol.RemoveObject(beam)];
                if (awaken != 0 && IzaroGargoyles.AwakenBuff is ushort awakenRow) player.Area.Buffs.ClearRow(g.Id, awakenRow);
                bool over, dead;
                (over, dead) = (arena.Over, GargoyleDead(player, g));
                if (!over && !dead && Emerges.SkillId is ushort emerge)
                    end.AddRange([.. InstanceProtocol.ActionStarted(g.Id, from.X, from.Y, from.X, from.Y, emerge, 0xffff, player.MonsterOrderFlags),
                        .. InstanceProtocol.ActionEnded(g.Id)]);
                await BroadcastIzaro(player, [.. end], $"0x02bd beam 0x{beam:x} ends{(over || dead ? "" : $", gargoyle 0x{g.Id:x} awakens")}");
                if (over) return;
                if (!dead) await WakeIzaroGargoyle(player, arena, g, g.AwakenSeconds, "awakens");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's gargoyles stopped: {ServerLog.Describe(ex)}"); }
    }

    // While he fights: a gargoyle killed takes its buff off Izaro; when the last of the arena's own dies he says so.
    static async Task WatchIzaroGargoyles(Player player, IzaroArena arena,
        Func<bool> here)
    {
        try
        {
            while (here())
            {
                List<(GargoyleSlot G, ushort Buff)> gone = [];
                bool allDead = false;
                if (arena.Over) return;
                foreach (var g in arena.Gargoyles.Where(g => g.Buff != 0 && GargoyleDead(player, g)))
                {
                    gone.Add((g, g.Buff));
                    g.Buff = 0;
                }
                if (gone.Count > 0) UpdateIzaroStats(arena);
                var own = arena.Gargoyles.Where(g => g.Carried is null).ToList();
                if (own.Count > 0 && !arena.AllGargoylesDeadSaid && own.All(g => GargoyleDead(player, g)))
                    allDead = arena.AllGargoylesDeadSaid = true;
                foreach (var (g, _) in gone) player.Area.Buffs.Clear(arena.Izaro, g.Effect.Buff, g.Id);
                if (allDead) await IzaroSays(player, arena.Izaro, IzaroGargoyles.AllDeadLine);
                await AreaDelay(player, 0.2);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Izaro's gargoyles' watch stopped: {ServerLog.Describe(ex)}"); }
    }
}
