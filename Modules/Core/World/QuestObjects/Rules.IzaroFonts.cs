using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    const string IzaroFonts = "PowerPylons";
    const string IzaroAllFontsDestroyedLine = "IzaroAllPylonsDestroyed";

    // BossPylon*.ot Transitionable (num_states 6): 1 lowered, 2 raising (lift_raise), 3 raised/active, 5 lowering
    // (lift_lower), 6 lowered. Its server part plays the lift clips (Art/Models/Misc/PopUpTrap/rig.amd: 4 lift_idle_down,
    // 5 lift_lower 3.333 s, 6 lift_raise 10.7 s), so the server sends them with the state changes.
    const byte FontLowered = 1, FontRaising = 2, FontRaised = 3, FontLowering = 5, FontDown = 6;
    const uint FontLiftIdleDownClip = 4, FontLiftLowerClip = 5, FontLiftRaiseClip = 6;

    static readonly (int Active, int OnDeath, string Family)[] IzaroFontCurses =
    [
        (5866, 1164, "Vulnerability"),
        (5865, 1161, "TemporalChains"),
        (5867, 1163, "ElementalWeakness"),
    ];

    static string IzaroFontsFinishLine(int alive) => $"IzaroFinishPylons{Math.Clamp(alive, 0, 3)}";

    sealed class IzaroFont(IzaroEffects.Effect effect, uint id)
    {
        public readonly IzaroEffects.Effect Effect = effect;
        public readonly uint Id = id;
        public SpawnedMonster? Monster;
        public (uint Id, AreaPopulation.RoomObject At)? Lift;
        public byte? Transition;
        public ushort Buff;
        public bool Up;
    }

    static bool IzaroFontDestroyed(Player player, IzaroFont font) =>
        font.Monster is { } actor && (actor.Dead || actor.Life == 0
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(font.Id), actor));

    static async Task PlaceIzaroFonts(Player player, IzaroArena arena)
    {
        var effects = IzaroEffects.Of(IzaroFonts, arena.Trial.Tier, returning: false);
        byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
        for (int i = 0; i < Math.Min(effects.Count, arena.Lifts.Count); i++)
        {
            var effect = effects[i];
            if (Monsters.Find(effect.Variety) is not { Supported: true } variety) continue;
            var lift = arena.Lifts[i];
            var at = FacingCentre(arena, lift.At);
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
                rotation: at.Angle, scripted: true, placement: MonsterPlacement.Established,
                shape: blob => blob with { TransitionState = FontLowered },
                owned: (_, actor) =>
                {
                    (actor.BusyUntil, actor.Aggro, actor.EntranceGrace, actor.SummonerId, actor.NoRewards, actor.ScriptHeld) =
                        (double.PositiveInfinity, false, true, 0, true, true);
                    actor.StunImmuneUntil = double.PositiveInfinity;
                });
            if (player.Area.Monsters.GetValueOrDefault(id) is not { } actor) continue;
            int transition = variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
            arena.Fonts.Add(new(effect, id)
            {
                Monster = actor, Lift = lift, Transition = transition < 0 ? null : (byte)transition,
            });
        }
    }

    static async Task<IzaroFont?> PlaceReturnedIzaroFont(Player player, IzaroEffects.Effect effect,
        AreaPopulation.RoomObject at, int from)
    {
        if (QuestObjectTypes.Find(effect.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
            return null;
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, info.Components, at.Angle, null,
            info.OwnModel ? null : info.Model);
        bool created = false;
        await global::Game.Private(player, async () =>
            created = await global::Game.SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(effect.Type), blob.Blob()),
                $"0x02bb {effect.Id} 0x{id:x} at ({at.X}, {at.Y}), left by trial {from}", wake: true, awaitBirth: false));
        return created ? new(effect, id) : null;
    }

    static async Task RaiseIzaroFonts(Player player, IzaroArena arena, Func<bool> here)
    {
        try
        {
            var boss = arena.Boss;
            var order = arena.Fonts.Where(f => f.Lift is not null && f.Monster is not null)
                .OrderBy(_ => AreaRng(player).Next()).ToList();
            for (int k = 0; k < order.Count; k++)
            {
                if (k > 0) await AreaDelay(player, IzaroPortals.RiseInterval);
                var font = order[k];
                if (arena.Over || !ReferenceEquals(arena.Boss, boss) || !here()) return;
                if (font.Lift is not { } lift || IzaroFontDestroyed(player, font)) continue;
                font.Up = true;
                List<byte> bytes = [.. LiftState(player, lift.Id, lift.At, IzaroFights.Raising)];
                if (font.Transition is byte raising)
                    bytes.AddRange(InstanceEntities.TransitionableUpdate(font.Id, raising, FontRaising));
                bytes.AddRange(InstanceProtocol.AnimationUpdate(font.Id, 0, FontLiftRaiseClip, 1));
                await BroadcastIzaro(player, [.. bytes], $"0x02bc {font.Effect.Id} 0x{font.Id:x} rises");
                _ = IzaroFontRisen(player, arena, font, boss, here);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro fonts stopped: {ServerLog.Describe(ex)}");
        }
    }

    static async Task IzaroFontRisen(Player player, IzaroArena arena, IzaroFont font, SpawnedMonster? boss, Func<bool> here)
    {
        try
        {
            await AreaDelay(player, IzaroStatues.RiseSeconds);
            if (arena.Over || !ReferenceEquals(arena.Boss, boss) || !here() || !font.Up
                || font.Monster is not { } actor || font.Lift is not { } lift || IzaroFontDestroyed(player, font))
                return;
            actor.EntranceGrace = false;
            List<byte> bytes = [.. LiftState(player, lift.Id, lift.At, IzaroFights.Raised)];
            if (font.Transition is byte up)
                bytes.AddRange(InstanceEntities.TransitionableUpdate(font.Id, up, FontRaised));
            await BroadcastIzaro(player, [.. bytes], $"0x02bc {font.Effect.Id} 0x{font.Id:x} up");
            await RunIzaroFont(player, arena, font, boss, here);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro font {font.Effect.Id} stopped: {ServerLog.Describe(ex)}");
        }
    }

    static Task ReleaseIzaroFonts(Player player, IzaroArena arena, Func<bool> here)
    {
        var boss = arena.Boss;
        bool buffed = false;
        foreach (var font in arena.Fonts.Where(f => f.Effect.Returning))
        {
            if (font.Effect.Buff != 0)
            {
                font.Buff = player.NextBuff++;
                player.Area.Buffs.Set(arena.Izaro, new(font.Effect.Buff, font.Id));
                buffed = true;
            }
            _ = RunIzaroFont(player, arena, font, boss, here);
        }
        if (buffed) UpdateIzaroStats(arena);
        return Task.CompletedTask;
    }

    static (Dictionary<uint, int> Stats, double Seconds) ResolveIzaroFontCurse(
        SkillCatalog skills, int effect, byte level, double defaultSeconds)
    {
        if (MonsterSkills.UseOf(skills, effect, level) is { } use)
            return (MonsterSkills.CursePlayerStats(use.Stats), use.Seconds > 0 ? use.Seconds : defaultSeconds);
        Dictionary<uint, int> filtered = [];
        double seconds = defaultSeconds;
        foreach (var (key, value) in GolemData.Skill(skills, effect, level).Stats)
        {
            if (key == Stat.BaseSkillEffectDuration)
            {
                if (value > 0) seconds = value / 1000.0;
                continue;
            }
            string name = Stats.Name(key);
            if (name.StartsWith("active_skill_", StringComparison.Ordinal)
                || name.Contains("area_of_effect", StringComparison.Ordinal)
                || name.StartsWith("skill_", StringComparison.Ordinal)
                || name.StartsWith("display_", StringComparison.Ordinal))
                continue;
            filtered[key] = value;
        }
        return (MonsterSkills.CursePlayerStats(filtered), seconds);
    }

    static async Task ApplyIzaroFontCurse(Player player, GameArea area, ushort row, uint casterId,
        IReadOnlyDictionary<uint, int> stats, double seconds, Func<bool> active)
    {
        var viewers = IzaroClients(player)
            .Where(p => ReferenceEquals(p.Area, area) && p.PlayerLife > 0 && !InGracePeriod(p)).ToArray();
        foreach (var target in viewers)
        {
            if (!active()) return;
            if (target.Closed || target.LeavingArea || target.PlayerLife == 0 || InGracePeriod(target)) continue;
            try { await AddPlayerDebuff(target, row, casterId, stats, seconds); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    static async Task RunIzaroFont(Player player, IzaroArena arena, IzaroFont font, SpawnedMonster? boss, Func<bool> here)
    {
        try
        {
            bool Current() => !arena.Over && ReferenceEquals(arena.Boss, boss) && here();
            if ((uint)font.Effect.Element >= IzaroFontCurses.Length) return;
            var (activeEffect, onDeathEffect, family) = IzaroFontCurses[font.Effect.Element];
            ushort row = AuraCatalog.BuffRow(family);
            if (row == 0) return;
            byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
            var skills = SkillsFor(player);
            var (stats, seconds) = ResolveIzaroFontCurse(skills, activeEffect, level, 5);
            var area = player.Area;
            double interval = Math.Max(1, seconds / 2);
            while (Current() && !IzaroFontDestroyed(player, font))
            {
                await ApplyIzaroFontCurse(player, area, row, font.Id, stats, seconds,
                    () => Current() && !IzaroFontDestroyed(player, font));
                for (double waited = 0; waited < interval && Current() && !IzaroFontDestroyed(player, font); waited += 0.2)
                    await AreaDelay(player, Math.Min(0.2, interval - waited));
            }
            if (font.Monster is not null && Current() && IzaroFontDestroyed(player, font))
            {
                var (deathStats, deathSeconds) = ResolveIzaroFontCurse(skills, onDeathEffect, level, 10);
                await ApplyIzaroFontCurse(player, area, row, font.Id, deathStats, deathSeconds, Current);
                var own = arena.Fonts.Where(f => f.Monster is not null).ToList();
                if (Current() && own.Count > 0 && !arena.AllFontsDeadSaid && own.All(f => IzaroFontDestroyed(player, f)))
                {
                    arena.AllFontsDeadSaid = true;
                    await IzaroSays(player, arena.Izaro, IzaroAllFontsDestroyedLine);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro font {font.Effect.Id} stopped: {ServerLog.Describe(ex)}");
        }
    }

    static async Task LowerIzaroFonts(Player player, List<IzaroFont> own)
    {
        if (own.Count == 0) return;
        List<IzaroFont> risen = [], unrisen = [];
        foreach (var f in own)
        {
            if (f.Monster is { } m)
            {
                m.EntranceGrace = true;
                m.ActionGeneration++;
            }
            if (IzaroFontDestroyed(player, f)) continue;
            if (f.Up && f.Lift is not null)
            {
                f.Up = false;
                risen.Add(f);
            }
            else
            {
                f.Up = false;
                unrisen.Add(f);
            }
        }
        foreach (var f in unrisen)
            await RetireIzaroMonster(player, f.Id, f.Monster);
        if (risen.Count == 0) return;
        var layout = player.Layout;
        var instance = player.Instance;
        var area = player.Area;
        Player? Live() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Layout, layout)
            ? player
            : global::Game.LiveAreaPlayer(player, instance) is { } next && ReferenceEquals(next.Layout, layout) ? next : null;
        _ = AreaFrames.Start(async () =>
        {
            void Strip()
            {
                foreach (var f in risen)
                    if (f.Monster is { } m && ReferenceEquals(area.Monsters.GetValueOrDefault(f.Id), m))
                    {
                        m.Dead = true;
                        m.Life = 0;
                        m.ActionGeneration++;
                        m.NoRewards = true;
                        area.Monsters.Remove(f.Id);
                        instance.World.MonsterOrigins.TryRemove(f.Id, out _);
                    }
            }
            try
            {
                await AreaDelay(player, IzaroChronos.LowerAfterSeconds);
                if (Live() is not { } lowering) return;
                List<byte> lowerBytes = [];
                foreach (var f in risen)
                {
                    if (f.Transition is byte t) lowerBytes.AddRange(InstanceEntities.TransitionableUpdate(f.Id, t, FontLowering));
                    lowerBytes.AddRange(InstanceProtocol.AnimationUpdate(f.Id, 0, FontLiftLowerClip, 1));
                    lowerBytes.AddRange(LiftState(lowering, f.Lift!.Value.Id, f.Lift.Value.At, IzaroFights.Lowering));
                }
                await BroadcastIzaro(lowering, [.. lowerBytes], $"0x02bc Izaro's {risen.Count} curse fonts go down");
                await AreaDelay(lowering, IzaroStatues.LowerSeconds);
                if (Live() is not { } down) return;
                List<byte> downBytes = [];
                foreach (var f in risen)
                {
                    if (f.Transition is byte t) downBytes.AddRange(InstanceEntities.TransitionableUpdate(f.Id, t, FontDown));
                    downBytes.AddRange(InstanceProtocol.AnimationUpdate(f.Id, 0, FontLiftIdleDownClip, 1));
                    downBytes.AddRange(LiftState(down, f.Lift!.Value.Id, f.Lift.Value.At, IzaroFights.Down));
                }
                await BroadcastIzaro(down, [.. downBytes], null);
                foreach (var f in risen)
                    await RetireIzaroMonster(down, f.Id, f.Monster);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
            finally
            {
                if (area.Owned || !area.Driven) Strip();
                else area.Defer(_ => Strip());
            }
        });
    }
}
