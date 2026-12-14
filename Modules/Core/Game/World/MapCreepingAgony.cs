using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string CreepingAgonyActor = "Metadata/Monsters/InvisibleFire/InvisibleFire";
    const string CreepingAgonyEffect = "InvisibleFireRighteousFire";
    const string CreepingAgonyArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/heart_area_damage/rig.ao";
    const string CreepingAgonyVisualKey = "Valdo/CreepingAgony/Visual";
    const ushort CreepingAgonyBuff = 19;

    sealed class CreepingAgony(MonsterCatalog.Variety variety, byte level, (int X, int Y) start, int radius, float scale, int perMinute)
    {
        public readonly MonsterCatalog.Variety Variety = variety;
        public readonly byte Level = level;
        public readonly (int X, int Y) Start = start;
        public readonly int Radius = radius;
        public readonly float Scale = scale;
        public readonly IReadOnlyDictionary<uint, int> Stats = new Dictionary<uint, int>
        {
            [Stat.BaseFireDamageTakenPerMinute] = perMinute,
        };
        public uint Actor, Visual;
        public bool Preparing;
    }

    static readonly RuleTable<GameArea, CreepingAgony?> CreepingAgonyAreas = new();

    static void PrepareCreepingAgonyActor(uint _, SpawnedMonster actor)
    {
        actor.NoRewards = true;
        actor.DamageImmune = true;
    }

    internal static Func<Player, double, Task>? CreepingAgonyBinding(Player player)
    {
        if (MapRunOf(player) is not { } run || run.Mods.Get(Stat.MapContainsCreepingAgony) <= 0) return null;
        var area = player.Area;
        var field = CreepingAgonyAreas.GetValue(area, _ => LoadCreepingAgony(player, run.Area.Level));
        if (field is null) return null;

        double nextCheck = 0;
        return async (member, _) =>
        {
            if (!CurrentGameWork || member.Closed || member.LeavingArea || member.Paused
                || !ReferenceEquals(member.Area, area) || !member.Connection.PlayerSent) return;
            double now = AreaTime(member);
            if (now < nextCheck || field.Preparing) return;
            nextCheck = now + 0.1;
            if (!area.Monsters.TryGetValue(field.Actor, out var source) || field.Visual == 0 || !area.Objects.Has(field.Visual))
            {
                if (!await PrepareCreepingAgony(member, field, now) || member.LeavingArea
                    || !area.Monsters.TryGetValue(field.Actor, out source)) return;
            }

            if (!source.Dead && member.PlayerLife > 0 && !InGracePeriod(member)
                && ArenaHazards.Distance(member.Walk.Position(now), source.Walk.Position(now)) <= field.Radius)
                await HoldPlayerDebuff(member, field, CreepingAgonyBuff, field.Actor, field.Stats);
            else await ReleasePlayerDebuff(member, field);
        };
    }

    static CreepingAgony? LoadCreepingAgony(Player player, int mapLevel)
    {
        if (Monsters.Find(CreepingAgonyActor) is not { Supported: true } variety) return null;
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(CreepingAgonyEffect);
        if (variety.GrantedEffects?.Contains(effect) != true) return null;
        byte level = (byte)Math.Clamp(mapLevel > 0 ? mapLevel : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        var native = skills.EffectStats(effect, skills.MonsterEffectLevel(effect, level)).ToDictionary(s => s.Item1, s => s.Item2);
        int perMinute = native.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        if (perMinute <= 0) return null;
        // The native skill gives the final radius modifier but omits the base. Use the generic spell radius.
        int baseRadius = SkillArea.BaseRadius(CreepingAgonyEffect, native.GetValueOrDefault);
        int radius = SkillArea.Radius(baseRadius, native.GetValueOrDefault, spell: true);
        if (FindCreepingAgonyPosition(player.Layout, radius) is not { } start) return null;
        return new(variety, level, start, radius, (float)radius / baseRadius, perMinute);
    }

    static async Task<bool> PrepareCreepingAgony(Player player, CreepingAgony field, double now)
    {
        field.Preparing = true;
        try
        {
            var kept = player.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Row == field.Variety.Row && p.Value.NoRewards);
            field.Actor = kept.Key;
            var source = kept.Value;
            if (source is null)
            {
                field.Actor = await SpawnMonster(player, field.Variety, field.Level, MonsterRarity.Normal,
                    field.Start.X, field.Start.Y, friendly: true, scripted: true, instanceOwned: true, bulk: true, nonBlocking: true,
                    owned: PrepareCreepingAgonyActor);
                if (!player.Area.Monsters.TryGetValue(field.Actor, out source)) return false;
            }

            if (field.Visual == 0 && uint.TryParse(player.Instance.ContentState.GetValueOrDefault(CreepingAgonyVisualKey),
                NumberStyles.None, CultureInfo.InvariantCulture, out uint keptVisual) && player.Area.Objects.Has(keptVisual))
                field.Visual = keptVisual;
            if (field.Visual != 0 && player.Area.Objects.Has(field.Visual)) return true;

            var at = source.Walk.Position(now);
            var visual = new EffectObject(at.X, at.Y, CreepingAgonyArt)
            {
                Scale = field.Scale,
                Flags0 = EffectObject.FixedRotation,
            };
            uint id = field.Visual = player.TakeObjectId();
            player.Instance.ContentState[CreepingAgonyVisualKey] = id.ToString(CultureInfo.InvariantCulture);
            await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()),
                "[map-content] Creeping Agony", wake: true, awaitBirth: false);
            return player.Area.Objects.Has(id);
        }
        finally { field.Preparing = false; }
    }

    static (int X, int Y)? FindCreepingAgonyPosition(AreaLayout layout, int radius)
    {
        // The map modifier supplies neither placement nor count. Place one reachable field outside the arrival.
        var anchor = layout.Anchor;
        for (int direction = 0; direction < 8; direction++)
        {
            double angle = direction * Math.Tau / 8;
            var target = (anchor.X + (int)Math.Round(radius * 2 * Math.Cos(angle)),
                anchor.Y + (int)Math.Round(radius * 2 * Math.Sin(angle)));
            var at = layout.WalkableFor(target.Item1, target.Item2, 1) ? target : layout.Near(target);
            if (ArenaHazards.Distance(anchor, at) <= radius || !layout.WalkableFor(at.Item1, at.Item2, 1)) continue;
            ClientPathfinder.FindPath(anchor, at, (x, y) => layout.WalkableFor(x, y, 1), layout.GridW, layout.GridH,
                null, 1, 0, 0, -1, ClientPathfinder.SearchLimit.Player, out bool reached);
            if (reached) return at;
        }
        return null;
    }
}
