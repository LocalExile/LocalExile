using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

static partial class Sirus
{
    const string Kirac = "Metadata/Monsters/Masters/KiracOrionThroneRoom", Zana = "Metadata/Monsters/Masters/ZanaOrionThroneRoom";
    const double IntroDuration = 24.2, KiracWoundedOffset = 44.2;
    /// <summary>Whether the 24.2 s laboratory confrontation plays. It is a staging scene, not part of the fight, so
    /// `Sirus_SkipIntro=1` opts into skipping it; the normal encounter plays by default, as the client's own area and
    /// its six portals expect.</summary>
    internal static readonly bool SkipIntro = Environment.GetEnvironmentVariable("Sirus_SkipIntro") == "1";
    internal sealed partial class Fight
    {
        uint introSirus, kirac, zana;
        readonly Dictionary<Player, uint> introEscapeNpcs = [];
        async Task EnsureIntroEscapeNpc(Player p)
        {
            if (IsStopped || stage != 1 || p.Closed || p.LeavingArea || introEscapeNpcs.ContainsKey(p)
                || scene.Trigger is not { } trigger
                || Npcs.Find(PortalEscapeNpc) is not { Supported: true } escapeNpc)
                return;
            try
            {
                uint npcId = await SpawnNpc(p, escapeNpc, trigger.X + 15, trigger.Y, -MathF.PI / 2);
                if (npcId == 0) return;
                if (IsStopped || stage != 1 || p.Closed || p.LeavingArea || !players.Contains(p))
                {
                    p.RemoveBlocker(npcId);
                    lock (p.Npcs) p.Npcs.Remove(npcId);
                    if (!p.Closed && !p.LeavingArea)
                    {
                        try { await SendWorldRemoval(p, npcId); }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                    }
                    return;
                }
                introEscapeNpcs[p] = npcId;
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
        }
        async Task AnimateIntroEscape(byte clip)
        {
            foreach (var (p, npcId) in introEscapeNpcs.ToArray())
            {
                if (p.Closed || p.LeavingArea) continue;
                try { await SendWorldRecord(p, npcId, InstanceProtocol.AnimationUpdate(npcId, 0, clip, 1), null); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
            }
        }
        async Task MoveAlly(Player c, uint actor, (int X, int Y) destination, double now)
        {
            if (actor == 0 || !c.Area.Monsters.TryGetValue(actor, out var monster)) return;
            var from = monster.Walk.Position(now);
            var to = c.Layout.Near(destination);
            monster.Walk.Order(to.X, to.Y, now);
            await State(c, actor, ("weary", 1), ("run", 1));
            await All(actor, InstanceProtocol.ActionStarted(actor, from.X, from.Y, to.X, to.Y, 0x2909,
                c.NextActionSequence(), 0x0408), true);
        }
        // Retail 8-line laboratory confrontation (24.2 s) followed by KiracWounded (5713) at +44.2 s.
        static readonly (double At, ushort Line, ushort Speaker)[] IntroLines =
        [
            (0.0, 5644, 408), (3.5, 5381, 416), (7.0, 5646, 408), (11.0, 5382, 416),
            (11.2, 5712, 415), (12.7, 5383, 416), (14.5, 5647, 408), (18.5, 5650, 408),
        ];
        async Task<uint> IntroAlly(Player c, string type, double now)
        {
            foreach (var (existingId, present) in c.Area.Monsters)
                if (present.Variety?.Id == type && !present.Dead)
                {
                    return existingId;
                }
            var point = c.Layout.Level?.RoomObjects.FirstOrDefault(p => p.Type == type);
            if (point is null || Monsters.Find(type) is not { Supported: true } v) return 0;
            uint key = await SpawnMonster(c, v, (byte)LevelFor(c), MonsterRarity.Normal,
                point.X, point.Y, friendly: true, rotation: point.Rotation, scripted: true,
                owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
            if (c.MinionOrigins.TryRemove(key, out var origin)) c.Instance.World.MonsterOrigins[key] = origin;
            return key;
        }
        async Task Intro(Player c, Player target, double now)
        {
            // The 24.2 s laboratory confrontation (Kirac, Zana, the six portals) is the staging scene the area is built
            // around; `Sirus_SkipIntro=1` starts the fight on the arena floor as if it had finished. The skip still has
            // to show the six portals, or a player who arrived in the laboratory has no way to reach Oriath.
            if (SkipIntro || scene.Trigger is not { } trigger)
            {
                await SetEnvStage(c, 1);
                c.Instance.SetState(Flag("IntroDone")); stage = 2;
                foreach (var p in Present.ToArray()) await UpdateShownTransitions(p, "Sirus fled to Oriath");
                return;
            }
            if (stage == 0)
            {
                if (Distance(target.Walk.Position(now), trigger) > 170) return;
                introAt = now; kiracWoundedAt = now + KiracWoundedOffset; stage = 1; introBeat = 0;
                await SetEnvStage(c, 1);
                var sirusAt = (X: trigger.X + 15, Y: trigger.Y);
                if (Npcs.Find(PortalEscapeNpc) is { Supported: true })
                {
                    foreach (var p in Present.ToArray()) await EnsureIntroEscapeNpc(p);
                }
                else
                {
                    introSirus = await Fx(c, sirusAt, Root + "AtlasExile5.ao", now + IntroDuration,
                        clip: 0, rotation: -MathF.PI / 2, temporary: false);
                }
                kirac = await IntroAlly(c, Kirac, now); zana = await IntroAlly(c, Zana, now);
                await MoveAlly(c, kirac, (trigger.X - 30, trigger.Y + 8), now);
                await MoveAlly(c, zana, (trigger.X - 40, trigger.Y - 8), now);
                Console.WriteLine("[Sirus] laboratory confrontation begins");
            }
            while (introBeat < IntroLines.Length && now - introAt >= IntroLines[introBeat].At)
            {
                var line = IntroLines[introBeat++]; await Voice(line.Line, line.Speaker);
                if (line.Line == 5646)
                {
                    if (introSirus != 0) await All(introSirus, InstanceProtocol.AnimationUpdate(introSirus, 0, 1, 1));
                    await AnimateIntroEscape(1);
                    await Fx(c, (trigger.X + 15, trigger.Y), Art + "Kirac_beam.ao", now + 2, clip: null,
                        rotation: -MathF.PI / 2, temporary: false);
                    await State(c, kirac, ("run", 0), ("dive", 1));
                    await State(c, zana, ("run", 0), ("react", 1));
                }
                if (line.Line == 5383)
                {
                    await State(c, kirac, ("injured", 1));
                    await State(c, zana, ("healing", 1));
                }
                if (line.Line == 5650)
                {
                    if (introSirus != 0) await All(introSirus, InstanceProtocol.AnimationUpdate(introSirus, 0, 2, 1));
                    await AnimateIntroEscape(2);
                }
            }
            if (now - introAt < IntroDuration) return;
            c.Instance.SetState(Flag("IntroDone")); stage = 2;
            if (introSirus != 0 && visuals.RemoveAll(fx => fx.Id == introSirus) > 0) await Remove(introSirus);
            introSirus = 0;
            foreach (var (p, npcId) in introEscapeNpcs.ToArray())
            {
                p.RemoveBlocker(npcId);
                lock (p.Npcs) p.Npcs.Remove(npcId);
                if (!p.Closed && !p.LeavingArea)
                {
                    try { await SendWorldRemoval(p, npcId); }
                    catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                }
            }
            introEscapeNpcs.Clear();
            foreach (var p in Present.ToArray())
            {
                await UpdateShownTransitions(p, "Sirus fled to Oriath");
            }
            Console.WriteLine("[Sirus] six laboratory portals ready");
        }
    }
}
