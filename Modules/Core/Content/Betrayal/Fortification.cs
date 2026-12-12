using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string Wall = "Metadata/Monsters/LeagueBetrayal/FortWall/FortWall";
    const string HealingTotem = "Metadata/Monsters/Totems/BetrayalHealingTotem";
    const string Beam = "BetrayalHealingBeam";
    const string Cannon = "Metadata/Monsters/LeagueBetrayal/FortTurret/FortTurret1";

    // Fort rooms name actual varieties in their point list, separate from the guard
    // markers in the object list. These are fixed placements, including turrets off the
    // walk grid. Keep living collision on the walls and the normal damage/kill path.
    static async Task PlaceFort(Player player, byte level, bool raid)
    {
        if (player.Layout.Level is not { } layout) return;
        string wall = raid ? Wall + "Safehouse" : Wall;
        string cannon = raid ? Cannon + "Safehouse" : Cannon;
        int walls = 0, turrets = 0, totems = 0;
        // Only FortWall.ot sets additional_life_scaling_index = 3.
        int life = raid ? 0 : ClientTables.TableOrEmpty("BetrayalWallLifeScalingPerLevel")
            .Where(row => row.Int("Level") == level).Select(row => row.Int("MoreLife")).FirstOrDefault();
        var wallMods = new MonsterModSet([], [], MonsterModEffects.None.Plus(MonsterModCatalog.EncounterLifeStat, life));
        foreach (var point in layout.RoomObjects)
        {
            if (!raid && point.Type == HealingTotem && Monsters.Find(point.Type) is { Supported: true } healer)
            {
                var skills = SkillsFor(player);
                int beam = skills.EffectRow(Beam);
                if (beam < 0 || healer.GrantedEffects?.Contains(beam) != true
                    || skills.FindByRow(0x4000, beam, level) is not { } action) continue;
                if (await SpawnMonster(player, healer, level, MonsterRarity.Normal, point.X, point.Y,
                    rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established,
                    scripted: true, ownedSkills: [action], owned: (_, body) =>
                    {
                        body.Attack = null;
                        body.RestoreAtEntry = body.ExcludedFromRemaining = true;
                    }) != 0) totems++;
                continue;
            }
            bool barrier = point.Type == wall;
            if (!barrier && point.Type != cannon || Monsters.Find(point.Type) is not { Supported: true } variety) continue;
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, point.X, point.Y,
                rotation: point.Rotation, bulk: true, placement: MonsterPlacement.Established,
                ownedKit: barrier ? null : BossKits.KitFromEffects(player, variety, level,
                    ClientTables.Table("MonsterVarieties").Row(variety.Row)?.Ints("GrantedEffectsKeys") ?? []),
                shape: barrier ? o => o with { TerrainBlocked = true } : null,
                extraMods: barrier ? wallMods : null, scripted: barrier, owned: (_, body) =>
                {
                    // FortWall inherits Melee. It never swings or chases.
                    if (barrier) body.Attack = null;
                    body.RestoreAtEntry = body.ExcludedFromRemaining = true;
                });
            if (id == 0) continue;
            if (barrier) walls++;
            else turrets++;
        }
        if (walls + turrets + totems != 0) Console.WriteLine($"[betrayal] Fortification: {walls} walls, {turrets} turrets, {totems} healing totems");
    }

    // This is a triggerable hull, wider than the monster's body. Each viewer owns its
    // walk/sight maps, even when sharing a restored fort or rejoining mid-siege.
    internal void BindFort(Player player)
    {
        if (LiveOf(player)?.Run.Plan is not { Job: Job.Fortification, MastermindStage: 0 }) return;
        bool changed = false;
        foreach (var (id, body) in player.Area.Monsters)
        {
            if (body.Dead || body.Life == 0 || body.Variety?.Id is not (HealingTotem or Wall or Wall + "Safehouse" or Cannon or Cannon + "Safehouse")) continue;
            body.RestoreAtEntry = body.ExcludedFromRemaining = true;
            if (body.Variety.Id is Cannon or Cannon + "Safehouse") continue;
            body.Attack = null;
            if (body.Variety.Id == HealingTotem || !player.Instance.World.MonsterOrigins.TryGetValue(id, out var source)
                || source.Object is not { TerrainBlocked: true } wall) continue;
            player.DoorBarriers[id] = ServerLevels.ModelWalkCells(Wall + ".ao", wall.GridX, wall.GridY, wall.Rotation, wall.Scale);
            player.SightDoorBarriers[id] = ServerLevels.ModelSightCells(Wall + ".ao", wall.GridX, wall.GridY, wall.Rotation, wall.Scale);
            changed = true;
        }
        if (changed) player.UpdateBarrier();
    }

    static void UnbindFort(Player player, IReadOnlyList<uint> removed)
    {
        foreach (var viewer in player.Instance.PlayersExcept(player.Id).Prepend(player))
        {
            if (viewer.Closed || !ReferenceEquals(player.Instance, viewer.Instance)) continue;
            bool changed = false;
            foreach (uint id in removed)
                changed |= viewer.DoorBarriers.Remove(id) | viewer.SightDoorBarriers.Remove(id);
            if (changed) viewer.UpdateBarrier();
        }
    }

    // A kill can land between unload and registration of the new kill handler.
    // Reconcile once on restore, before the approach or a new wave can start.
    static async Task RestoreWalls(Player player)
    {
        var down = player.Area.Monsters.Where(p => (p.Value.Dead || p.Value.Life == 0)
            && p.Value.Variety?.Id is Wall or Wall + "Safehouse").Select(p => p.Key).ToArray();
        foreach (uint id in down) await OpenWall(player, id);
    }

    static async Task OpenWall(Player player, uint id)
    {
        UnbindFort(player, [id]);
        var origins = player.Instance.World.MonsterOrigins;
        while (origins.TryGetValue(id, out var source))
        {
            if (source.Object is not { TerrainBlocked: true } wall) return;
            if (origins.TryUpdate(id, source with { Object = wall with { TerrainBlocked = false } }, source)) break;
        }
        await SendWorldRecord(player, id, InstanceEntities.BlockageUpdate(id, false), $"0x01c6 Fortification wall 0x{id:x} opened");
    }

    internal sealed class Healing(uint[] totems)
    {
        public readonly uint[] Totems = totems;
        public readonly Dictionary<uint, (uint Source, double Starts)> Channels = [];
        public double Next;
    }

    // ArchitectHealingBeam requires an allied target. Let a totem support one nearby
    // defender and never stack the same regeneration buff. The normal recovery system
    // then handles suppression, damage and replication once for the entire area.
    static async Task HealFort(Player player, Live[] all, double now)
    {
        var state = all[0].Fort ??= new([.. player.Area.Monsters.Where(p => p.Value.Variety?.Id == HealingTotem).Select(p => p.Key)]);
        if (state.Totems.Length == 0 || now < state.Next) return;
        state.Next = now + .25;
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(Beam);
        if (effect < 0) return;
        HashSet<uint> busy = [];
        foreach (var live in all)
        {
            var run = live.Run;
            if (run.Current != BetrayalRun.Stage.Fight || run.MemberBody is not SpawnedMonster { Dead: false, Life: > 0 } target) continue;
            var at = target.Walk.Position(now);
            var channel = state.Channels.GetValueOrDefault(run.Member);
            uint source = 0;
            double nearest = double.PositiveInfinity;
            foreach (uint id in state.Totems)
            {
                if (busy.Contains(id) || player.Area.Monsters.GetValueOrDefault(id) is not
                    { Dead: false, Life: > 0, Hostile: true, Variety: { Id: HealingTotem } type } totem) continue;
                double distance = Distance(at, totem.Walk.Position(now));
                if (distance > type.AggroRange) continue;
                if (channel.Source == id) { source = id; break; }
                if (distance < nearest) (source, nearest) = (id, distance);
            }
            if (source == 0)
            {
                target.RemoveTemporaryStats(Beam);
                state.Channels.Remove(run.Member);
                continue;
            }
            busy.Add(source);
            if (channel.Source != source)
            {
                if (channel.Source != 0) target.RemoveTemporaryStats(Beam);
                state.Channels[run.Member] = (source, now + skills.CastTimeMs(effect) / 1000d);
                var caster = player.Area.Monsters[source];
                var cell = caster.Walk.Position(now);
                await SendWorldRecord(player, source, InstanceProtocol.ActionStartedNow(source, cell.X, cell.Y, at.X, at.Y,
                    0x4000, caster.NextSequence(), 0x0800, run.Member), "Betrayal healing beam");
            }
            else if (now >= channel.Starts && !target.TemporaryStats.ContainsKey(Beam))
            {
                int level = skills.MaxLevelAt(effect, run.Level);
                int rate = skills.EffectStats(effect, level).FirstOrDefault(s => s.Item1 == Stat.LifeRegenerationRatePerMinutePct).Item2;
                if (rate > 0) target.SetTemporaryStats(Beam, new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = rate });
            }
        }
    }

    static async Task ClearFort(Player player)
    {
        List<uint> removed = [];
        using (ProjectileMutation(player))
        {
            foreach (var (id, body) in player.Area.Monsters)
            {
                if (body.Dead || !body.ExcludedFromRemaining || body.Variety?.Id is not (HealingTotem or Wall or Wall + "Safehouse" or Cannon or Cannon + "Safehouse")) continue;
                body.Dead = true;
                body.Life = 0;
                body.ActionGeneration++;
                removed.Add(id);
            }
            foreach (uint id in removed)
            {
                player.Area.Monsters.Remove(id);
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            if (removed.Count > 0) player.Area.MonstersVersion++;
        }
        UnbindFort(player, removed);
        foreach (uint id in removed)
            await SendWorldRemoval(player, id, "Betrayal fort cleared");
    }
}
