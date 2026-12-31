using GameServer.Core.World;

public static class LivingCollision
{
    public const int PlayerSize = 1;
    public static int Size(SpawnedMonster m) => m.Variety is { } v ? Math.Clamp(v.ObjectSize - 1, -1, 127) : 2;
    // Moving around bodies and presenting a blocking body are separate native properties. An untargetable
    // buried actor still blocks at 141e65ae0; a nonblocking actor must still run its own movement/goal checks.
    public static bool StepsWithBodies(SpawnedMonster m) => !m.Dead && m.Life > 0 && !m.WorldHidden && Size(m) >= 0;
    public static bool Blocks(SpawnedMonster m) => StepsWithBodies(m) && !m.NonBlocking && m.Variety?.PositionedBlocking != false && !Phases(m);
    /// <summary>Whether a player walker passes through this monster: allied minions and hired mercenary companions carry
    /// Positioned +0x1e0 bit 15 (0x8000) on the wire so same-team players walk through them while hostiles stay blocked.</summary>
    public static bool PlayerPassesThrough(SpawnedMonster m) => m.AlliedMinion || m.IsAlliedCompanion;
    /// <summary>A monster whose type phases through objects: no body to the others, and stopped by none of theirs (the
    /// client's player walked straight through Maven's orbs and they through each other, path searches and step checks
    /// traced 2026-11-10). Terrain and stationary objects still stop it.</summary>
    public static bool Phases(SpawnedMonster m) => m.Variety?.Phases == true || m.Effects[Stat.PhaseThroughObjects] != 0;

    /// <summary>Publishes a monster's phasing stats to the area after its stat graph steps. On a driven area this
    /// thread does not own (a module unload runs off-frame), the write is deferred to the area's next frame so the
    /// frame-owned stats are not changed on the calling thread. The lambdas live in this gateway assembly, not the
    /// unloading module. A monster which phases by itself keeps its phasing.</summary>
    public static void PublishPhasing(GameArea area, uint id, SpawnedMonster monster)
    {
        void Publish(GameArea world)
        {
            int value = Phases(monster) ? 1 : 0;
            world.Stats.Set(id, Stat.VirtualPhaseThroughObjects, value);
            world.Stats.Set(id, Stat.PhaseThroughObjects, value);
        }
        monster.AfterStatsRebuild((_, _) =>
        {
            if (area.Driven && !area.Owned) area.Defer(Publish);
            else Publish(area);
        });
    }

    /// <summary>Clears a retiring monster's phasing stats directly on the area's thread, for the module unload path
    /// where the area's Stats phase is dropped and an AfterStatsRebuild callback would never run. Rebuilds dirty
    /// stats first so the published value is the monster's current one.</summary>
    public static void RetirePhasing(GameArea area, uint id, SpawnedMonster monster)
    {
        void Publish(GameArea world)
        {
            if (monster.StatsDirty) monster.RebuildStats();
            int value = Phases(monster) ? 1 : 0;
            world.Stats.Set(id, Stat.VirtualPhaseThroughObjects, value);
            world.Stats.Set(id, Stat.PhaseThroughObjects, value);
        }
        if (area.Driven && !area.Owned) area.Defer(Publish);
        else Publish(area);
    }

    /// <summary>Clears copied buff rows (row, source object, tag) on an area, on the area's own frame when it is
    /// driven and this thread does not own it. The rows are copied before the module clears its buff list, so the
    /// deferred clear still clears what the monster had; no module delegate is stored in the gateway by this path.
    /// </summary>
    public static void ClearBuffRows(GameArea area, uint id, (ushort Row, uint Caster, ushort Tag)[] rows)
    {
        void Clear(GameArea world)
        {
            foreach (var (row, caster, tag) in rows)
                if (row > 0) world.Buffs.Clear(id, row, caster, tag: tag);
        }
        if (area.Driven && !area.Owned) area.Defer(Clear);
        else Clear(area);
    }
}
