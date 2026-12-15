using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int HexfieldBaseRadius = 22;
    const ushort PunishmentBuffRow = 81;
    const string HexfieldTeleport = "EASArchnemesisCurseZoneTeleport";

    static readonly (int Variety, string Curse, uint Flag, string Art, (int X, int Y) Offset)[] HexfieldTypes =
    [
        (4860, "Vulnerability", Stat.YouAreCursedWithVulnerability, "vulnerability_aoe_doom", (36, 20)),
        (4861, "TemporalChains", Stat.YouAreCursedWithTemporalChains, "temporal_chains_aoe_doom", (-36, -20)),
        (4862, "ElementalWeakness", Stat.YouAreCursedWithElementalWeakness, "elemental_weakness_aoe_doom", (46, -27)),
        (4863, "Punishment", Stat.YouAreCursedWithPunishment, "punishment_aoe_doom", (-46, 27)),
    ];

    sealed class MapHexfields(Player player)
    {
        public readonly Random Movement = new(unchecked((int)player.Area.Seed ^ 0x48604863));
        public readonly Hexfield[] Fields = ReadHexfields(player);
        public bool Preparing;
    }

    sealed class Hexfield(MonsterCatalog.Variety variety, ushort buff, Dictionary<uint, int> stats, string art,
        (int X, int Y) offset, int radius, int reach, double cooldown)
    {
        public readonly MonsterCatalog.Variety Variety = variety;
        public readonly ushort Buff = buff;
        public readonly Dictionary<uint, int> Stats = stats;
        public readonly string Art = art;
        public readonly string VisualKey = $"Valdo/Hexfield/{variety.Row}/Visual";
        public readonly (int X, int Y) Offset = offset;
        public readonly int Radius = radius, Reach = reach;
        public readonly double Cooldown = cooldown;
        public uint Actor, Visual;
        public double NextMove;
    }

    static readonly RuleTable<GameArea, MapHexfields> Hexfields = new();

    internal static Func<Player, double, Task>? MapHexfieldBinding(Player player)
    {
        if (MapModsOf(player)?.Get(Stat.MapSupporterCurseFieldDaemonSpawn) is not > 0) return null;
        double nextCheck = 0;
        return (member, _) =>
        {
            double now = AreaTime(member);
            if (now < nextCheck || member.Closed || member.LeavingArea || !member.Connection.PlayerSent) return Task.CompletedTask;
            nextCheck = now + 0.1;
            return TickMapHexfields(member, now);
        };
    }

    static Hexfield[] ReadHexfields(Player player)
    {
        var skills = SkillsFor(player);
        int movement = skills.EffectRow(HexfieldTeleport);
        double cooldown = skills.CooldownMs(movement, 1) / 1000d;
        if (movement < 0 || cooldown <= 0) return [];
        var moveStats = skills.EffectStats(movement, 1).ToDictionary(s => s.Item1, s => s.Item2);
        int reach = ActionClasses.SpellActionDistance(movement, moveStats.GetValueOrDefault);
        List<Hexfield> fields = [];
        foreach (var (row, curse, flag, art, offset) in HexfieldTypes)
        {
            if (Monsters.Find(row.ToString(CultureInfo.InvariantCulture)) is not { Supported: true } variety
                || variety.GrantedEffects?.Contains(movement) != true) continue;
            int aura = skills.EffectRow("Archnemesis" + curse + "Aura");
            if (!variety.GrantedEffects.Contains(aura)) continue;
            var native = skills.EffectStats(aura, 1).ToDictionary(s => s.Item1, s => s.Item2);
            if (native.GetValueOrDefault(Stat.CurseApplyAsAura) == 0) continue;
            var stats = native.Where(s => CurseRecipientStats.Contains(s.Key)).ToDictionary();
            stats[flag] = 1;
            if (curse == "Vulnerability") stats[Stat.CursedByVulnerability] = 1;
            // The daemon rows name the native auras, but omit their radius and spawn count. Use the shared
            // 22-cell hex radius and one of each native variety in the same map.
            int radius = SkillArea.Radius(HexfieldBaseRadius, native.GetValueOrDefault, spell: true);
            fields.Add(new(variety, CurseCatalog.All[curse].Buff, stats,
                $"Metadata/Effects/Spells/curses_02/area/{art}.ao", offset, radius, reach, cooldown));
        }
        return [.. fields];
    }

    static async Task TickMapHexfields(Player player, double now)
    {
        var world = Hexfields.GetValue(player.Area, _ => new(player));
        if (world.Preparing) return;
        world.Preparing = true;
        try
        {
            foreach (var field in world.Fields)
                await TickHexfieldActor(player, world, field, now);
        }
        finally { world.Preparing = false; }

        var position = player.Walk.Position(now);
        foreach (var field in world.Fields)
        {
            if (player.Area.Monsters.TryGetValue(field.Actor, out var actor) && !actor.Dead
                && ArenaHazards.Distance(position, actor.Walk.Position(now)) <= field.Radius)
                await HoldPlayerDebuff(player, field, field.Buff, field.Actor, field.Stats);
            else await ReleasePlayerDebuff(player, field);
        }
    }

    static async Task TickHexfieldActor(Player player, MapHexfields world, Hexfield field, double now)
    {
        if (!player.Area.Monsters.TryGetValue(field.Actor, out var actor))
        {
            var kept = player.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Row == field.Variety.Row);
            field.Actor = kept.Key;
            actor = kept.Value;
            if (actor is null)
            {
                var start = player.Layout.Near((player.Layout.SpawnX + field.Offset.X, player.Layout.SpawnY + field.Offset.Y));
                int level = MapRunOf(player)?.Area.Level ?? 0;
                if (level <= 0) level = ServerLevels.AreaLevel(player.Layout.Id);
                field.Actor = await SpawnMonster(player, field.Variety, (byte)Math.Clamp(level, 1, 100), MonsterRarity.Normal, start.X, start.Y,
                    friendly: true, scripted: true, instanceOwned: true, bulk: true, nonBlocking: true,
                    owned: (_, fieldActor) => { fieldActor.NoRewards = true; fieldActor.DamageImmune = true; });
                if (!player.Area.Monsters.TryGetValue(field.Actor, out actor)) return;
            }
            field.NextMove = now + field.Cooldown;
        }

        if (field.Visual == 0 && uint.TryParse(player.Instance.ContentState.GetValueOrDefault(field.VisualKey),
            NumberStyles.None, CultureInfo.InvariantCulture, out uint keptVisual))
            field.Visual = keptVisual;
        var at = actor.Walk.Position(now);
        if (now >= field.NextMove)
        {
            field.NextMove = now + field.Cooldown;
            // Room-scale hops make it possible to follow or avoid the field. Native movement reach is a ceiling.
            int stride = Math.Clamp(field.Reach, 1, field.Radius * 2);
            double angle = world.Movement.NextDouble() * 2 * Math.PI;
            var next = player.Layout.Near((at.X + (int)Math.Round(stride * Math.Cos(angle)),
                at.Y + (int)Math.Round(stride * Math.Sin(angle))));
            if (next != at)
            {
                actor.Walk.Teleport(next.X, next.Y, now);
                at = next;
                await SendWorldRecord(player, field.Actor, InstanceProtocol.Teleport(field.Actor, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    "[map-content] roaming Hexfield moved");
                if (field.Visual != 0 && player.Area.Objects.Has(field.Visual))
                    await SendWorldRemoval(player, field.Visual, null);
                field.Visual = 0;
            }
        }

        if (field.Visual != 0 && player.Area.Objects.Has(field.Visual)) return;
        var visual = new EffectObject(at.X, at.Y, field.Art)
        {
            Scale = (float)field.Radius / HexfieldBaseRadius,
            Flags0 = EffectObject.FixedRotation,
        };
        uint id = field.Visual = player.TakeObjectId();
        player.Instance.ContentState[field.VisualKey] = id.ToString(CultureInfo.InvariantCulture);
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()),
            "[map-content] roaming Hexfield", wake: true, awaitBirth: false);
    }

    internal static void ApplyPlayerPunishmentOnHit(Player player, uint enemyId, SpawnedMonster enemy, double now)
    {
        if (!enemy.Hostile || !HasPlayerDebuff(player, PunishmentBuffRow)) return;
        int milliseconds = PlayerStatValues(player).GetValueOrDefault(Stat.DebilitateSelfForXMillisecondsOnHit);
        if (milliseconds <= 0) return;
        _ = AreaFrames.Start(() => AddPlayerDebuff(player, DebilitateBuffRow, enemyId, DebilitateStats,
            milliseconds / 1000d, endsOnDeath: true));
    }
}
