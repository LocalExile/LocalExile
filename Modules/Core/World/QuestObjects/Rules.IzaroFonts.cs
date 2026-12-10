using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    const string IzaroFonts = "PowerPylons";
    static readonly (int Effect, string Family)[] IzaroFontCurses =
        [(5866, "Vulnerability"), (5865, "TemporalChains"), (5867, "ElementalWeakness")];

    sealed class IzaroFont(IzaroEffects.Effect effect, uint id, (int X, int Y) at)
    {
        public readonly IzaroEffects.Effect Effect = effect;
        public readonly uint Id = id;
        public readonly (int X, int Y) At = at;
        public SpawnedMonster? Monster;
        public (uint Id, AreaPopulation.RoomObject At)? Lift;
        public uint? Railing;
        public byte? Transition;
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
                shape: blob => blob with { TransitionState = 1 },
                owned: (_, actor) =>
                {
                    actor.ScriptHeld = actor.EntranceGrace = true;
                    actor.NoRewards = true;
                });
            if (player.Area.Monsters.GetValueOrDefault(id) is not { } actor) continue;
            int transition = variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
            arena.Fonts.Add(new(effect, id, (at.X, at.Y))
            {
                Monster = actor, Lift = lift, Transition = transition < 0 ? null : (byte)transition,
            });
        }
    }

    static async Task<IzaroFont?> PlaceReturnedIzaroFont(Player player, IzaroEffects.Effect effect,
        AreaPopulation.RoomObject at)
    {
        if (QuestObjectTypes.Find(effect.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
            return null;
        uint id = player.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, info.Components, at.Angle, 0,
            info.OwnModel ? null : info.Model);
        if (!await global::Game.SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(effect.Type), blob.Blob()),
                $"0x02bb {effect.Id} 0x{id:x} returns", wake: true))
            return null;
        return new(effect, id, (at.X, at.Y));
    }

    static async Task RunIzaroFonts(Player player, IzaroArena arena, Func<bool> here)
    {
        try
        {
            var boss = arena.Boss;
            bool Current() => !arena.Over && ReferenceEquals(arena.Boss, boss) && here();
            var returned = arena.Fonts.Where(f => f.Effect.Returning).ToArray();
            foreach (uint railing in returned.Select(f => f.Railing).OfType<uint>().Distinct())
            {
                if (!Current()) return;
                await LowerIzaroRailing(player, railing);
            }

            int ownIndex = 0;
            foreach (var font in arena.Fonts)
            {
                double riseDelay = font.Effect.Returning ? 0 : ownIndex++ * 5;
                _ = RunIzaroFont(player, font, riseDelay, Current);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro fonts stopped: {ServerLog.Describe(ex)}");
        }
    }

    static async Task RunIzaroFont(Player player, IzaroFont font, double riseDelay, Func<bool> current)
    {
        try
        {
            if (font.Lift is { } lift && font.Monster is { } actor)
            {
                if (riseDelay > 0) await AreaDelay(player, riseDelay);
                if (!current()) return;
                await BroadcastIzaro(player, LiftState(player, lift.Id, lift.At, IzaroFights.Raising), null);
                if (font.Transition is byte raising)
                    await BroadcastIzaro(player, InstanceEntities.TransitionableUpdate(font.Id, raising, 2), null);
                await AreaDelay(player, IzaroStatues.RiseSeconds);
                if (!current()) return;
                actor.EntranceGrace = false;
                await BroadcastIzaro(player, LiftState(player, lift.Id, lift.At, IzaroFights.Raised), null);
                if (font.Transition is byte up)
                    await BroadcastIzaro(player, InstanceEntities.TransitionableUpdate(font.Id, up, 3), null);
            }
            byte level = (byte)Math.Clamp(LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed), 1, 100);
            var (effect, family) = IzaroFontCurses[font.Effect.Element];
            var skills = SkillsFor(player);
            ushort row = AuraCatalog.BuffRow(family);
            if (row == 0) return;
            var curse = MonsterSkills.UseOf(skills, effect, level);
            double seconds = curse is { Seconds: > 0 } ? curse.Seconds : 5;
            var stats = MonsterSkills.CursePlayerStats(curse?.Stats ?? GolemData.Skill(skills, effect, level).Stats);
            var area = player.Area;
            while (current() && !IzaroFontDestroyed(player, font))
            {
                double now = AreaTime(player);
                var viewers = player.Frames.Players().Where(p => ReferenceEquals(p.Area, area)
                    && !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && !InGracePeriod(p)).ToArray();
                foreach (var target in viewers)
                    if (current() && !IzaroFontDestroyed(player, font) && Dist(target.Walk.Position(now), font.At) <= 48)
                        await AddPlayerDebuff(target, row, font.Id, stats, seconds);
                if (current()) await AreaDelay(player, Math.Max(1, seconds / 2));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro font stopped: {ServerLog.Describe(ex)}");
        }
    }
}
