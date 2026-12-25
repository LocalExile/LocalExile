using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;
using Stage = GameServer.Modules.Betrayal.BetrayalRun.Stage;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    internal const string MastermindArea = "BetrayalMastermindFight";
    const string FirstForm = "Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1";
    const string FinalForm = "Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2";
    const string Entrance = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/ArenaMiddle";
    const string Garden = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/ArenaMiddle2";
    const string Volatile = "Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaHalfSkeleton";
    const string WaveKey = "Betrayal.Catarina.wave";

    internal static void OnDrops(DropRoll roll)
    {
        if (roll.Monster.VarietyId != FinalForm) return;
        roll.Changes.Add((drop, rng) =>
        {
            if (drop.Item.Rarity != ItemRarity.Unique) return [drop];
            var items = ItemsFor(roll.Player);
            if (drop.Item.Mods.Any(m => items.Mods.ByHash(m.Hash)?.Domain == VeiledOrbs.VeiledDomain)) return [drop];
            var uniques = UniquesFor(roll.Player);
            if (uniques.DefinitionOf(drop.Item) is not { } basis
                || !BetrayalRewards.MastermindVeiledUniques.Contains(basis.Name))
                return [drop];
            if (BetrayalRewards.CreateVeiledUnique(uniques, basis, drop.Item.ItemLevel, rng) is not { } veiled)
                return [drop];
            return [drop with { Item = UniqueCatalog.WithUniqueSockets(veiled, drop.Type, items, rng,
                naturalDropSockets: true) }];
        });
    }

    // The Ziggurat boss has no Garden controller. Her .ot hides the staff on
    // create_state_engage_0, while the default no_normal_staff=0 shows it.
    // Keep both mesh callbacks consistent until her first committed attack.
    // The standalone variant (7357) declares the states but has no callbacks.
    internal static StateMachineData? MapBossStaff(MonsterCatalog.Variety variety, StateMachineData? states) =>
        variety.Row == 7356 && states != null && states.TryGet("engage", out int engaged) && engaged == 0
            ? states.Set("no_normal_staff", 1) : states;

    internal static void EngageMapBoss(Player player, uint id, SpawnedMonster body, int effect,
        MonsterKitHooks.ActionLifecyclePhase phase, double now)
    {
        if (phase != MonsterKitHooks.ActionLifecyclePhase.Started || body.Variety?.Row != 7356 || !body.Hostile
            || body.States == null || !body.States.TryGet("engage", out int engaged) || engaged != 0) return;
        SendAfter(player, 0, () => MonsterPresent(player, id, body)
            ? SetMonsterStateAsync(player, id, body, [("engage", 1), ("no_normal_staff", 0)], "0x02bc Ziggurat Catarina engages")
            : Task.CompletedTask);
    }

    // The entrance, gauntlet and Sculpture Garden are separate walk grids joined by generated transitions.
    // Both arena markers belong to this level. Never place the second fight in the entrance component.
    internal static List<Live> PlaceMastermind(AreaPopulated area)
    {
        var layout = area.Player.Layout;
        var result = new List<Live>();
        for (int stage = 1; stage <= 2; stage++)
        {
            string marker = stage == 1 ? Entrance : Garden;
            if (layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == marker) is not { } point
                || Monsters.Find(stage == 1 ? FirstForm : FinalForm) is not { Supported: true } variety) return [];
            // The pack planner has already placed mapboss1 and mapboss2 before AreaPopulated.
            // Own these same monsters, including their origins and rewards, for the whole fight.
            var pair = area.Player.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Row == variety.Row && !p.Value.Dead);
            var cell = pair.Value?.Walk.Position(AreaTime(area.Player)) ?? (point.X, point.Y);
            var member = new Member(0, "Catarina", Job.Unassigned, (ushort)variety.Row);
            var plan = new BetrayalPlan.Plan(member, cell, 0, cell, 0, point.Rotation, [], [], []) { MastermindStage = stage };
            var run = new BetrayalRun(plan, area.Level) { Member = pair.Key, MemberBody = pair.Value };
            result.Add(new(run));
            Console.WriteLine($"[betrayal] Catarina {stage} at {cell} mapboss=0x{pair.Key:x}");
        }
        foreach (var live in result)
            if (live.Run.MemberBody is SpawnedMonster body) BindMastermind(area.Player, live.Run, body);
        return result;
    }

    static void BindMastermind(Player player, BetrayalRun run, SpawnedMonster body)
    {
        bool waiting = run.Current == Stage.Waiting;
        body.LifePhases = run.Plan.MastermindStage == 2 ? MastermindGates(player) : new LifePhaseGate([KneelLifePercent]);
        // A module reload may rebind the body in the middle of a rune. Keep the current
        // floor active until the party charges it, even if the boss has regenerated life.
        bool channeling = run.Plan.MastermindStage == 2 && run.Current == Stage.Fight && Channeling(player);
        if (channeling) body.LifePhases.Begin(0, body.MaxLife);
        body.NoRewards = run.Plan.MastermindStage == 1;
        // BetrayalCatarinaFinal.ot keeps the loot off screen during the death sequence.
        if (run.Plan.MastermindStage == 2)
            body.SetTemporaryStats(FinalForm, new Dictionary<uint, int> { [Stat.MonsterDelayItemDropsMillis] = 13000 });
        body.ScriptHeld = waiting || channeling;
        body.DamageImmune = waiting;
        if (waiting) body.BusyUntil = double.PositiveInfinity;
        else if (body.TemporarilyAllied && double.IsPositiveInfinity(body.BusyUntil)) body.BusyUntil = AreaTime(player);
        body.SetTemporaryAllyUntil(waiting ? double.PositiveInfinity : 0);
    }

    // QuestStates 449–454. Reconstruct the tracker on re-entry without starting either fight again.
    internal static string Milestone(BetrayalRun first, BetrayalRun second) => second.Current switch
    {
        >= Stage.Chosen => "Completed",
        Stage.Defeated => "Defeated2",
        Stage.Fight => "Seen2",
        _ when first.Current >= Stage.Defeated => "Defeated1",
        _ when first.Current == Stage.Fight => "Seen1",
        _ => "Entered",
    };

    static Task MastermindTracker(Player owner, Live[] all) =>
        SetQuestFlags(owner, ["BetrayalOwner", "JunMission-Catarina" + Milestone(all[0].Run, all[1].Run)]);

    // Four waves for the four boss target markers. Thresholds and wave composition are server tuning.
    internal static LifePhaseGate MastermindGates(int waves)
    {
        var phases = new LifePhaseGate([80, 60, 40, 20, KneelLifePercent]);
        for (int i = 0; i < Math.Clamp(waves, 0, 4); i++) { phases.Begin(0, 100); phases.Finish(); }
        return phases;
    }

    static LifePhaseGate MastermindGates(Player player) =>
        MastermindGates(int.TryParse(player.Instance.ContentState.GetValueOrDefault(WaveKey), out int n) ? n : 0);

    // Both forms play teleport_01 (1 s): applyEPK at 146 ms, contact at 377,
    // removeEPK at 547. Only the entrance form also hides before contact.
    // Sample the accepted swing, so an interrupt or a new runner restores visibility.
    static Task TeleportFade(Player player, uint id, SpawnedMonster body, double now)
    {
        double length = body.BusyUntil - body.SwingOrderedAt - player.LockstepActionTail;
        double progress = length > 0 && !body.Dead && !body.ScriptHeld && body.LifePhases?.Active != true
            && body.SwingGeneration == body.ActionGeneration && body.Attack is { Effect: 6819 or 6808, Use.Shape: MonsterSkillShape.Travel }
            ? (now - body.SwingOrderedAt) / length : 0;
        int fade = progress is >= .146 and < .547 ? 1 : 0;
        int hidden = fade == 1 && progress < .377 ? 1 : 0;
        return SetMonsterStateAsync(player, id, body, [("teleporting_epk", fade), ("teleporting", hidden)]);
    }

    async Task AdvanceMastermind(Player player, Live live, double seconds)
    {
        var run = live.Run;
        bool last = run.Plan.MastermindStage == 2;
        if (live.Revive?.At != null) await RaiseDjinn(player, live, AreaTime(player));
        if (run.Current >= Stage.Defeated) return;
        var all = AllOf(player);
        if (run.Current == Stage.Waiting)
        {
            var cell = run.Plan.MemberCell;
            if (last && all[0].Run.Current != Stage.Done || !Clients(player).Any(c => CanStart(c, run.Plan, AreaTime(player)))
                || Monsters.Find(run.Plan.Member.Variety) is not { Supported: true } variety) return;
            if (run.Member == 0)
            {
                run.Member = await SpawnMonster(player, variety, run.Level, MonsterRarity.Unique, cell.X, cell.Y,
                    rotation: (float)run.Plan.MemberRotation, owned: (_, m) => BindMastermind(player, run, m));
            }
            if (run.Member == 0 || !player.Area.Monsters.TryGetValue(run.Member, out var spawned)) return;
            run.MemberBody = spawned;
            run.Advance(Stage.Waiting);
            BindMastermind(player, run, spawned);
            if (last) await SetMonsterStateAsync(player, run.Member, spawned, "engage", 1);
            else await StartRevival(player, live);
            if (Owner(player) is { } owner) await MastermindTracker(owner, all);
            return;
        }
        if (run.MemberBody is not SpawnedMonster body || body.LifePhases is not { } phases) return;
        var garden = last ? await GardenOf(player, live) : null;
        if (garden != null && !body.Dead)
        {
            if (live.Waves.Length != 0) await AdvanceGuards(player, live, AreaTime(player));
            await AdvanceVolatiles(player, garden);
            await AdvanceStaff(player, run, body, garden);
            if (garden.Active >= 0)
            {
                using (ProjectileMutation(player)) phases.Begin(body.Life, body.MaxLife);
                body.ScriptHeld = true;
                await AdvanceChannel(player, run, body, phases, garden, seconds);
                return;
            }
        }
        bool transition;
        using (ProjectileMutation(player)) transition = body.Dead || phases.Begin(body.Life, body.MaxLife);
        await TeleportFade(player, run.Member, body, AreaTime(player));
        if (!transition) return;
        if (last && !body.Dead && phases.NextPercent > KneelLifePercent)
        {
            int wave = phases.Completed;
            try
            {
                var point = player.Layout.Level?.RoomObjects.Where(o => o.Type == "Metadata/MiscellaneousObjects/BossTargetMarkerSerialized")
                    .ElementAtOrDefault(wave);
                var centre = point == null ? run.Plan.MemberCell : (X: point.X, Y: point.Y);
                if (garden != null && wave < garden.Corners.Count)
                    RaiseGraves(player, live, garden, wave);
                if (garden != null) await RaiseSkeleton(player, run, garden, centre);
            }
            finally
            {
                if (garden != null && wave < garden.Corners.Count)
                    await Channel(player, run, body, garden, wave);
                else
                {
                    using (ProjectileMutation(player)) phases.Finish();
                    player.Instance.ContentState[WaveKey] = phases.Completed.ToString();
                }
            }
            return;
        }
        if (!run.Advance(Stage.Fight)) return;
        if (garden != null)
        {
            await EndGarden(player, run, body, garden);
            await ClearGuards(player, live);
            await AdvanceVolatiles(player, garden, retire: true);
        }
        if (!last)
        {
            await SetMonsterStateAsync(player, run.Member, body, "finished", 1);
            run.Advance(Stage.Defeated);
            await Leave(player, live);
        }
        else if (body.Dead)
        {
            run.Advance(Stage.Defeated);
            run.Advance(Stage.Chosen);
        }
        else
        {
            var cell = body.Walk.Position(AreaTime(player));
            body.ScriptHeld = true;
            body.Aggro = false;
            body.ActionGeneration++;
            body.Walk.StopAt(AreaTime(player));
            body.SetTemporaryAllyUntil(double.PositiveInfinity);
            await ActorStance(player, run.Member, KneelStance, "Catarina");
            run.ChoiceCell = cell;
            run.Choice = player.Instance.World.TakeObjectId();
            byte[] choice = BetrayalWire.Create(run.Choice, BetrayalWire.ChoiceType,
                BetrayalWire.ChoiceBody(cell, run.Plan.MemberRotation, run.Member, run.Plan.Member.Row));
            await SendWorldCreate(player, run.Choice, () => choice, $"0x02bb Execute Catarina at {cell}", awaitBirth: false);
        }
        if (Owner(player) is { } tracker) await MastermindTracker(tracker, all);
    }

    // CatarinaHalfSkeleton.ot forces placement and grants Emerge and these defences.
    static readonly MonsterModSet SkeletonMods = new([], [], MonsterModEffects.None
        .Plus(Stat.ImmuneToCurses, 1).Plus(Stat.ImmuneToAurasFromOtherEntities, 1)
        .Plus(Stat.BaseCannotBeStunned, 1).Plus(Stat.CannotBeKnockedBack, 1));

    static async Task RaiseSkeleton(Player player, BetrayalRun run, GardenFight garden, (int X, int Y) at)
    {
        if (Monsters.Find(Volatile) is not { Supported: true } add) return;
        var skeletons = garden.Skeletons(player);
        uint id = await SpawnMonster(player, add, run.Level, MonsterRarity.Normal, at.X, at.Y,
            scripted: true, placement: MonsterPlacement.Established, extraMods: SkeletonMods,
            owned: (_, skeleton) => skeleton.NoRewards = true);
        if (id == 0) return;
        skeletons.Add(id);
        await PlayEmerge(player, id, add);
    }

    // The half skeleton grants only BetrayalCatarinaVolatileExplode. Its actor has no SpellAreaOfEffect
    // clip for a cast. Chase and trigger the geometry spell on contact, once, without a normal attack.
    static Task AdvanceVolatiles(Player player, GardenFight garden, bool retire = false) =>
        garden.Skeletons(player) is { Count: > 0 } skeletons ? AdvanceVolatiles(player, skeletons, retire) : Task.CompletedTask;

    static async Task AdvanceVolatiles(Player player, List<uint> skeletons, bool retire)
    {
        double now = AreaTime(player);
        List<Player>? clients = null;
        var instance = player.Instance;
        var catalog = SkillsFor(player);
        bool removed = false;
        for (int i = skeletons.Count - 1; i >= 0; i--)
        {
            uint id = skeletons[i];
            if (player.Area.Monsters.GetValueOrDefault(id) is not { Dead: false, Scripted: true, Variety.Id: Volatile } body)
            {
                skeletons.RemoveAt(i);
                continue;
            }
            var at = body.Walk.Position(now);
            if (!retire)
            {
                if (body.Asleep || body.BusyUntil > now || MonsterActionFactor(body, now) <= 0) continue;
                clients ??= Clients(player);
                if (clients.Where(c => c.PlayerLife > 0 && !InGracePeriod(c))
                    .MinBy(c => Distance(at, c.Walk.Position(now))) is not { } target) continue;
                var goal = target.Walk.Position(now);
                if (Distance(at, goal) > body.Variety!.AttackRange)
                {
                    if (body.Walk.MovementBlocked(now)) continue;
                    body.BusyUntil = now + .5;
                    int generation = ++body.ActionGeneration;
                    await SendMonsterAction(player, id, body, generation, () =>
                    {
                        var here = body.Walk.Order(goal.X, goal.Y, AreaTime(player));
                        return InstanceProtocol.ActionStarted(id, here.X, here.Y, goal.X, goal.Y, 0x2909,
                            player.NextActionSequence(), 0x0408);
                    });
                    continue;
                }
                var skill = body.SkillIds.FirstOrDefault(s => catalog.EffectId(s.Effect) == "BetrayalCatarinaVolatileExplode");
                // The spawned attack has already applied the skill's 50% physical-to-fire conversion.
                if (skill.Id != 0 && body.Attack is { } blast && blast.Effect == skill.Effect)
                {
                    double radius = SkillArea.Radius(Geometry(catalog, skill.Effect).Int("__col6"), key => body.Effects[key], spell: true);
                    body.Walk.StopAt(now);
                    await SendWorldRecord(player, id, InstanceProtocol.InstantAction(id, skill.Id, at.X, at.Y, triggered: true),
                        $"0x01ce Volatile Skeleton 0x{id:x} detonates");
                    await ResolveBlast(clients, instance, id, body, blast, at, radius, DamageToMinions(catalog, skill.Effect, body.Level));
                }
            }
            using (ProjectileMutation(player))
            {
                if (!ReferenceEquals(player.Instance, instance)) return;
                skeletons.RemoveAt(i);
                if (body.Dead || player.Area.Monsters.GetValueOrDefault(id) != body) continue;
                body.Dead = true;
                body.Life = 0;
                body.ActionGeneration++;
                CleanupDeadMonsterLocked(player.Area, id, body);
                removed = true;
            }
            await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, 0), "0x01b1 Volatile Skeleton expires");
        }
        if (removed) await SendRemainingMonsters(player);
    }

    // Death goes through normal monster kill handling, including the Catarina2 boss pool, only once.
    static async Task ExecuteMastermind(Player player, Live live, Live[] all)
    {
        var run = live.Run;
        if (run.MemberBody is not SpawnedMonster body) return;
        using (ProjectileMutation(player))
        {
            if (body.Dead || !player.Area.Monsters.TryGetValue(run.Member, out var current) || current != body
                || !run.Advance(Stage.Defeated)) return;
            body.SetTemporaryAllyUntil(0);
            body.ScriptHeld = false;
            body.LifePhases = null;
            CaptureLethalStateLocked(player, body);
            body.Life = 0;
            body.Dead = true;
            body.ActionGeneration++;
            CleanupDeadMonsterLocked(player.Area, run.Member, body);
            CollectVaalSoulAtDeathLocked(player, body);
            run.Advance(Stage.Chosen);
        }
        var witnesses = Witnesses(player);
        await SendWorldRemoval(player, run.Choice, "0x02bd Catarina executed");
        run.Choice = 0;
        await SendWorldRecord(player, run.Member, InstanceProtocol.LifeUpdate(run.Member, 0), "0x01b1 Catarina dies");
        await MonsterKilled(player, run.Member, body, byHit: false);
        await RevealSculpture(player, witnesses);
        await MastermindTracker(player, all);
        // NPCs 365 only has JunTalkAfterKillingCatarina (NPCTalk 1951/1952).
        // The Garden has no Jun point. Use the field placement beside the defeated boss.
        await Investigation.BringJun(player, run);
    }

    // Animation and death are instance-wide. Only damage resolution is per player.
    static async Task ResolveBlast(List<Player> clients, InstanceState instance, uint id, SpawnedMonster body,
        MonsterAttack blast, (int X, int Y) at, double radius, double minionFactor)
    {
        foreach (var client in clients)
            await ArenaHazards.Hit(client, id, body, blast, pos => Distance(pos, at) <= radius,
                () => !body.Dead && ReferenceEquals(client.Instance, instance), minionFactor);
    }
}
