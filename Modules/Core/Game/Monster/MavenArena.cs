using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>One Writ arena per instance. The area keeps the actors and replays the fixtures, including the latest
/// forcefield and blockage records, to each new viewer. Only the Maven body is replaced between rounds.</summary>
sealed class MavenArena
{
    const string Middle = "Metadata/MiscellaneousObjects/ArenaMiddle";
    const string Surrogate = "Metadata/MiscellaneousObjects/SpecificLootSurrogate";
    const string Platform = "Metadata/Terrain/EndGame/MapAtlasMaven/Objects/MavenPlatform_";
    const string StateKey = "MavenArena.state";
    static readonly RuleTable<InstanceState, MavenArena> Arenas = new();

    sealed record PersistedState(uint Middle, uint[] Rings, int BodyX, int BodyY, int CentreX, int CentreY,
        int Round, bool Memory, bool Exposed, bool Emerged, bool Finished);

    internal static MavenArena? Of(Player player)
    {
        if (player.Layout.Id != MavenNucleus.Area) return null;
        if (Arenas.TryGetValue(player.Instance, out var arena)) return arena;
        return TryRehydrate(player);
    }

    static MavenArena? TryRehydrate(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(StateKey, out var raw)) return null;
        PersistedState? saved;
        try { saved = JsonSerializer.Deserialize<PersistedState>(raw); }
        catch { return null; }
        if (saved is null || saved.Rings is not { Length: 3 }) return null;
        var restored = new MavenArena
        {
            middle = saved.Middle,
            bodySpawn = (saved.BodyX, saved.BodyY),
            Centre = (saved.CentreX, saved.CentreY),
            Round = saved.Round,
            Memory = saved.Memory,
            Exposed = saved.Exposed,
            emerged = saved.Emerged,
            finished = saved.Finished,
        };
        Array.Copy(saved.Rings, restored.rings, 3);
        foreach (var m in player.Area.Monsters.Values)
        {
            if (m.Variety?.Id == MavenNucleus.Nucleus) restored.brain = m;
            else if (m.Variety?.Id == MavenNucleus.Maven && (!m.Dead || restored.body is null)) restored.body = m;
        }
        return Arenas.GetValue(player.Instance, _ => restored);
    }

    void Persist(InstanceState instance) => instance.ContentState[StateKey] = JsonSerializer.Serialize(
        new PersistedState(middle, [.. rings], bodySpawn.X, bodySpawn.Y, Centre.X, Centre.Y,
            Round, Memory, Exposed, emerged, finished));

    internal static void CleanupOnUnload()
    {
        foreach (var (instance, arena) in Arenas)
        {
            if (arena.adds.Count == 0) continue;
            var ids = arena.adds.ToArray();
            arena.adds.Clear();
            var area = instance.World.Area;
            if (area.Driven && !area.Owned) area.Defer(_ => CampaignBossHelpers.RetireMonsters(area, instance.World, ids));
            else CampaignBossHelpers.RetireMonsters(area, instance.World, ids);
        }
    }

    readonly uint[] rings = new uint[3];
    readonly HashSet<uint> adds = [];
    uint middle;
    SpawnedMonster? body, brain;
    (int X, int Y) bodySpawn;
    internal (int X, int Y) Centre { get; private set; }
    internal int Round { get; private set; }
    internal bool Memory { get; private set; }
    internal bool Exposed { get; private set; }
    bool emerged, finished, transitioning;

    // Only one member of the pair attacks at a time. Remember the accepted order, never the previous
    // connection or its target id. The fight already owns the pending contacts and projectiles.
    sealed record Cast(SpawnedMonster Actor, int Generation, long Until, ushort Skill, ushort Sequence,
        (int X, int Y) Aim, bool Self);
    Cast? cast;

    internal void RememberCast(SpawnedMonster actor, int generation, long frame, double seconds,
        ushort skill, ushort sequence, (int X, int Y) aim, uint? target)
    {
        if (actor != body && actor != brain) return;
        long until = frame + (long)Math.Ceiling(seconds * 1000 / Program.FrameMs);
        cast = new(actor, generation, until, skill, sequence, aim, target == actor.ObjectId);
    }

    internal void ReplayCast(Player viewer)
    {
        if (cast is not { Actor: var actor } c || viewer.Area.Frame >= c.Until || c.Generation != actor.ActionGeneration
            || actor.Dead || actor.Life == 0 || actor.EntranceGrace || actor.Asleep || actor.WorldHidden
            || !viewer.Area.Delta.HasCreateFor(actor.ObjectId, viewer)) return;
        uint id = actor.ObjectId;
        var from = actor.Walk.Position(AreaTime(viewer));
        viewer.Area.Delta.Add(id, InstanceProtocol.ActionStarted(id, from.X, from.Y, c.Aim.X, c.Aim.Y,
            c.Skill, c.Sequence, viewer.MonsterOrderFlags, c.Self ? id : null), null, only: viewer);
    }

    public static async Task Populate(Player player, byte level, (int X, int Y) spawn)
    {
        var arena = Arenas.GetOrCreateValue(player.Instance);
        if (arena.brain is not null) return;
        var placements = CampaignBossHelpers.AreaPlacements(player);
        var marker = placements.Of(Middle).FirstOrDefault();
        var loot = placements.Of(Surrogate).FirstOrDefault();
        arena.bodySpawn = spawn;
        arena.Centre = marker is null ? CampaignBossHelpers.WalkableNear(player, (spawn.X - 65, spawn.Y - 1)) : (marker.X, marker.Y);
        var (x, y) = arena.Centre;
        arena.middle = await Create(player, Middle, new(x, y, ["Positioned", "BaseEvents"]));
        uint surrogate = await Create(player, Surrogate, new(loot?.X ?? spawn.X, loot?.Y ?? spawn.Y, ["Positioned", "BaseEvents"]));

        // MavenPlatform_Base defines forcefield at component 3. Only _1 and _2 append TriggerableBlockage.
        for (int i = 0; i < arena.rings.Length; i++)
        {
            string[] components = i == 2 ? ["Positioned", "BaseEvents", "Animated", "StateMachine"]
                : ["Positioned", "BaseEvents", "Animated", "StateMachine", "TriggerableBlockage"];
            arena.rings[i] = await Create(player, Platform + (i + 1),
                new(x + 1, y + 1, components, Blocked: false) { StateMachine = new([0], 0) });
        }

        await arena.SpawnBody(player, level);
        var (bx, by) = player.LaterFormPoints.GetValueOrDefault(MavenNucleus.Nucleus, (x + 101, y + 1));
        await SpawnMonster(player, Monsters.Find(MavenNucleus.Nucleus)!, level, MonsterRarity.Unique, bx, by,
            alone: false, unrisen: false, nonBlocking: true,
            shape: o => o with { Variables = [EntityVariable.Entity(0xdeddc667, surrogate)] },
            owned: (_, m) =>
            {
                arena.brain = m;
                m.EntranceGrace = true;
                m.RestoreAtEntry = true;
                // The Nucleus is not the kill that pays: it collapses into the final core. Its loot pool is rolled
                // by the final Maven death (KillRewards maps TheMaven to AtlasBosses.MavenBrain), so an early kill
                // grants nothing.
                m.NoRewards = true;
            });
        arena.Persist(player.Instance);
        if (arena.body is { } maven)
            await arena.SpawnRing(player, maven, MavenNucleus.Phase1Orbs, spawn, MavenNucleus.Phase1Radius);
    }

    async Task SpawnRing(Player player, SpawnedMonster owner, string[] varieties, (int X, int Y) centre, int radius)
    {
        foreach (var (variety, x, y) in MavenNucleus.Around(varieties, centre, radius))
            await CampaignBossHelpers.SpawnAdd(player, variety, owner.Level, (x, y), owner.ObjectId, adds);
    }

    internal void TrackAdd(uint id)
    {
        if (id != 0 && !adds.Contains(id)) adds.Add(id);
    }

    async Task ClearRing(Player player, bool allArenaAdds = false)
    {
        var retire = new HashSet<uint>(adds);
        // Also retire untracked Maven orbs/daemons and recursive SummonerId descendants (such as small orbs
        // spawned by parent beam/degen orbs or body skills) so no hazards linger across phases or after death.
        bool added;
        do
        {
            added = false;
            foreach (var (id, m) in player.Area.Monsters.ToArray())
            {
                if (m.Dead || m.OwnerId is > 0 || m.IsAlliedCompanion || retire.Contains(id)) continue;
                if (id == brain?.ObjectId || id == body?.ObjectId) continue;
                bool isDescendant = m.SummonerId is uint summoner
                    && (retire.Contains(summoner) || summoner == body?.ObjectId || summoner == brain?.ObjectId);
                bool isMavenAdd = m.Variety?.Id.StartsWith("Metadata/Monsters/MavenBoss/", StringComparison.OrdinalIgnoreCase) == true;
                if (allArenaAdds || isDescendant || isMavenAdd)
                {
                    retire.Add(id);
                    added = true;
                }
            }
        } while (added);
        if (retire.Count > 0)
            await CampaignBossHelpers.RetireMonsters(player, retire);
        adds.Clear();
    }

    static async Task<uint> Create(Player player, string type, QuestObject fixture)
    {
        uint id = player.TakeObjectId();
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type),
            fixture.Blob()), wake: true)) throw new InvalidOperationException($"Failed to create {type}");
        return id;
    }

    async Task SpawnBody(Player player, byte level)
    {
        Memory = Round > 0;
        await SpawnMonster(player, Monsters.Find(MavenNucleus.Maven)!, level, MonsterRarity.Unique, bodySpawn.X, bodySpawn.Y,
            alone: false, unrisen: false, shape: o => o with
            {
                // Round 0 keeps 3.29 TheCollector's 7-state defaults (zoom=0, pre_emerge_fx=1, recreating=0);
                // only recreated bodies during memory rounds set zoom=1, pre_emerge_fx=0, recreating=1.
                StateMachine = Memory
                    ? o.StateMachine?.Set("zoom", 1).Set("pre_emerge_fx", 0).Set("recreating", 1)
                    : o.StateMachine,
                Variables = [EntityVariable.Entity(0xb350ac3a, flags: 1, middle)],
            },
            owned: (_, m) =>
            {
                body = m;
                m.EntranceGrace = Memory;
                // The final Maven bar's death is the victory: let its kill roll the mapped loot pool.
                m.RestoreAtEntry = true;
            });
    }

    internal async Task Step(Player player, double now)
    {
        if (finished || transitioning || brain is null || body is null) return;
        uint id = brain.ObjectId;
        // The fight ends when the Maven body itself falls on the final bar. The Nucleus is collapsed into the
        // final core rather than killed, and an early death of it must not tear the arena down.
        if (body.Dead || body.Life == 0)
        {
            transitioning = true;
            finished = true;
            Persist(player.Instance);
            try
            {
                await ClearRing(player, allArenaAdds: true);
                await Platforms(player, false, false);
            }
            finally { transitioning = false; }
            return;
        }
        if (!emerged)
        {
            if (brain.Asleep || !player.AiEnabled || CampaignBossHelpers.NearestLivingTarget(player, Centre, now) is null) return;
            transitioning = true;
            emerged = true;
            Persist(player.Instance);
            try
            {
                await SetMonsterStateAsync(player, id, brain, "emerged", 1);
                await Platforms(player, true, false);
            }
            finally { transitioning = false; }
        }
        if (Exposed || (!body.Dead && body.Life > 0)) return;

        transitioning = true;
        Exposed = true;
        Persist(player.Instance);
        try
        {
            brain.LifePhases?.Finish();
            var to = CampaignBossHelpers.WalkableNear(player, (Centre.X + 1, Centre.Y + 1));
            brain.Walk.Teleport(to.X, to.Y, now);
            await SendWorldRecord(player, id, InstanceProtocol.Teleport(id, to.X, to.Y,
                worldZ: InstanceProtocol.FollowTerrainZ), null);
            await SetMonsterStateAsync(player, id, brain, [("shield", 2), ("bodyfx", 0)]);
            await Platforms(player, false, true);
            brain.EntranceGrace = false;
            brain.Aggro = true;
            await ClearRing(player);
            await SpawnRing(player, brain, MavenNucleus.Phase2Cores, Centre, MavenNucleus.Phase2Radius);
        }
        finally { transitioning = false; }
    }

    internal async Task Recreate(Player player, SpawnedMonster nucleus)
    {
        if (!Exposed || transitioning || nucleus != brain) return;
        transitioning = true;
        Exposed = false;
        nucleus.EntranceGrace = true;
        nucleus.ActionGeneration++;
        Round++;
        CancelMonsterAction(player.Area, nucleus);
        try
        {
            await SetMonsterStateAsync(player, nucleus.ObjectId, nucleus,
                [("life_threshold", Round), ("bodyfx", 1), ("shield", 0)]);
            await Platforms(player, true, false);
            await ClearRing(player);
            await SpawnBody(player, nucleus.Level);
            Persist(player.Instance);
        }
        finally { transitioning = false; }
    }

    internal async Task FinishMemory(Player player, SpawnedMonster maven)
    {
        if (body != maven) return;
        Memory = false;
        Persist(player.Instance);
        maven.EntranceGrace = false;
        await SetMonsterStateAsync(player, maven.ObjectId, maven,
            [("recreating", 0), ("boss_life_bar", 1), ("global_first_aggro", 1)]);
    }

    async Task Platforms(Player player, bool field, bool outer)
    {
        for (int i = 0; i < rings.Length; i++)
        {
            uint id = rings[i];
            await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, 3, new([field ? 1 : 0], 0)), null);
            // Retail polarity: MavenPlatform_1 (i=0) blocks only when outer/brain-exposed (outer=true);
            // MavenPlatform_2 (i=1) blocks during forcefield body phase (!outer && field).
            if (i < 2) await SendWorldRecord(player, id, InstanceEntities.BlockageUpdate(id, i == 0 ? outer : !outer && field), null);
        }
    }

    /// <summary>Switches the three ring objects' forcefield state (component 3): 1 = corrupted (Maven phases),
    /// 0 = uncorrupted. The .ot's client state machine swaps the platform effect packs on this transition
    /// (corrupt.epk / uncorrupt.epk); the corrupt to uncorrupt switch is the golden wash over the whole platform
    /// block that marks the Brain Blast transition. Unlike <see cref="SetOuterPlatforms"/> this never touches the
    /// TriggerableBlockage, so it can be combined freely with it.</summary>
    internal async Task SetForcefieldVisual(Player player, bool corrupt)
    {
        for (int i = 0; i < rings.Length; i++)
            if (rings[i] != 0)
                await SendWorldRecord(player, rings[i], InstanceEntities.StateMachineUpdate(rings[i], 3, new([corrupt ? 1 : 0], 0)), null);
    }

    /// <summary>Opens or closes the two outer safe platforms for a Brain Blast (only the TriggerableBlockage, never
    /// the forcefield StateMachine, which drives the platform's fadein/fadeout visual). The blockages are the whole
    /// mechanism: MavenPlatform_1's walk hull (MavenPlatform_01.ao, walk_tri) covers the arena ring r~81..134
    /// except two ~40 degree wedges centred on east (0 degrees) and west (180 degrees), where the two outer platforms
    /// sit (PlatformA/B at ~98 cells out); MavenPlatform_2's hull (MavenPlatform_02.ao) covers the full ring. Blocked
    /// inner + open middle therefore leaves exactly those two wedges walkable; open inner + blocked middle closes the
    /// whole ring again (the state MavenArena.Step's emerged transition leaves it in).</summary>
    internal async Task SetOuterPlatforms(Player player, bool open)
    {
        if (rings[0] == 0 || rings[1] == 0) return;
        await SendWorldRecord(player, rings[0], InstanceEntities.BlockageUpdate(rings[0], open), null);
        await SendWorldRecord(player, rings[1], InstanceEntities.BlockageUpdate(rings[1], !open), null);
    }
}
