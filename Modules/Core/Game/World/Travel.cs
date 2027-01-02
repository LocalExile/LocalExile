using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Data.Terrain.Generation;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

public static partial class Game
{
    // Reserve an object walk and its original token atomically with the same recovery/read-time check as skills.
    // An interaction dispatched before a hit may not capture a new token after that hit cancels the old action.
    public static bool TryBeginObjectWalk(Player player, double requestedAt, int x, int y, double reach,
        out (int Action, double Now, (int X, int Y) Here, (int X, int Y) Stop, double Arrive) started,
        bool centreRange = false, int tolerance = -1)
    {
        started = default;
        using (ProjectileMutation(player))
        {
            double checkNow = ProjectileWorldTime(player);
            if (player.Closed || player.PlayerLife == 0 || PlayerActionBlocked(player, requestedAt, checkNow)) return false;
            CancelMeleeRepeats(player, checkNow);
            double now = player.Connection.LockstepClient
                ? player.Connection.LockstepFrame?.Start ?? checkNow
                : checkNow;
            if (player.Connection.LockstepClient) StepWalkers(player, now);
            int action = BumpPlayerAction(player);
            SetChannelSkill(player, 0, now);
            var (here, stop, arrive) = centreRange ? player.Walk.Approach(x, y, reach, now, tolerance) : player.Walk.WalkUpTo(x, y, (int)reach, now);
            started = (action, now, here, stop, arrive);
            return true;
        }
    }

    // Controller interaction can arrive without the mouse press bit. Suppress repeats only while this
    // target's walk or dialogue is still current. A cancelled walk must allow another attempt.
    static readonly RuleTable<Player, ObjectInteraction> ObjectInteractions = new();

    internal sealed class ObjectInteraction : IDisposable
    {
        internal readonly uint Target;
        internal readonly int Action;
        internal volatile bool Ended;

        internal ObjectInteraction(Player player, uint target, int action)
        {
            (Target, Action) = (target, action);
            ObjectInteractions.AddOrUpdate(player, this);
        }

        public void Dispose() => Ended = true;
    }

    internal static bool RepeatedInteraction(Player player, uint target) =>
        target != 0 && (player.TalkingTo == target || ObjectInteractions.TryGetValue(player, out var pending)
            && !pending.Ended && pending.Target == target && pending.Action == player.ActionCount);

    static ushort InteractionSkill(Player player, uint target, ushort skill)
    {
        if (skill == 0)
            lock (player.Npcs)
                if (player.Npcs.ContainsKey(target)) return 0x266;
        // An unbound attack on a breakable needs the chest walk and open, even in lockstep.
        return skill is 0 or SkillCatalog.FirstSkillId && !player.Area.Monsters.ContainsKey(target)
            && CampaignChests.Contains(player, target, breakableOnly: true) ? (ushort)0x266 : skill;
    }

    // An area transition click. Plain: change area (0x2b4 now, the move itself once the client acknowledges with 0x2cd).
    // With Ctrl: list the destination's instances (0xae) for the client's instance chooser.
    public static Task OnUseObject(Player player,
        InstanceTransfer.UseSkillOnObject use, double requestedAt) =>
        OnUseObject(player, use, requestedAt, rawRequestedAt: null);

    internal static async Task OnUseObject(Player player,
        InstanceTransfer.UseSkillOnObject use, double requestedAt, double? rawRequestedAt,
        WhirlingBladesInput? bufferedWhirl = null)
    {
        if (PlayerActionBlocked(player, requestedAt, AreaTime(player))) return;
        ushort skill = InteractionSkill(player, use.TargetId, use.SkillId);
        if (skill != use.SkillId) use = use with { SkillId = skill };
        if (SkillsFor(player).IsGemSkill(use.SkillId))
        {
            var requested = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
            if (requested.Name is not null && GemSkillInstanceDisabled(player, requested.Effect, use.SkillId) is not null) return;
        }
        if (LyingOnBeach(player))
        {
            await WakeUpOnBeach(player, null, TutorialObjects.GetUpSequence, 0, requestedAt);
            return;
        }
        if (InTown(player) && (SkillsFor(player).IsGemSkill(use.SkillId) || use.SkillId == SkillCatalog.FirstSkillId)) return;
        if (SkillsFor(player).IsGemSkill(use.SkillId) || use.SkillId == SkillCatalog.FirstSkillId)
            await EndGracePeriod(player, action: true);
        // An encounter actor can acquire an NPC component's dialogue without changing its monster identity.
        if (use.SkillId == 0x266)
        {
            SpawnedNpc? speaker;
            lock (player.Npcs) speaker = player.Npcs.GetValueOrDefault(use.TargetId);
            if (speaker is null || speaker.Npc.Id == BanditChoices.In(player)?.Variety)
                speaker = BanditChoices.Speaker(player, use.TargetId);
            if (speaker is not null)
            {
                await TalkToNpc(player, use, speaker, requestedAt);
                return;
            }
        }
        SpawnedMonster? target;
        target = player.Area.Monsters.GetValueOrDefault(use.TargetId);
        // Predictive C→S 0x0024 can arrive for a totem, trap, or mine when the cursor hovers over a non-hostile or dead
        // actor, an existing totem/trap/mine, a ground item, or another world object: cast it on that target's cell
        // instead of dropping it or triggering item pickup / object interaction.
        if (target is not { Hostile: true, Dead: false, OwnerId: null } && GroundPlaceableGemSkill(player, use.SkillId, use.TargetId))
        {
            await CastGroundPlaceableOnObject(player, use, target, requestedAt);
            return;
        }
        if (target is not null)
        {
            if (use.SkillId != SkillCatalog.FirstSkillId)
                await CastOn(player, use, target, requestedAt, walkedUp: false, rawRequestedAt, bufferedWhirl);
            else if (target.Hostile) await Attack(player, use, target, requestedAt);   // not the player's own minion
            return;
        }
        // Self-casts and links to another player are stationary actions on a player entity.
        var recipient = !SkillsFor(player).IsGemSkill(use.SkillId) ? null
            : use.TargetId == player.Id ? player : LivePlayerLinkTarget(player, use.TargetId, use.SkillId);
        if (recipient is not null)
        {
            var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
            bool ravenous = SkillsFor(player).EffectId(gem.Effect) == RavenousEffect;
            bool detonateDead = gem.Name is not null && NeedsDetonateDeadCorpseAdmission(player, use.SkillId, gem.Effect);
            double at = AreaTime(player);
            (int X, int Y) self = default, aim = default;
            if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
                gem.Name is null ? null : CooldownForSkill(player, use.SkillId), false,
                () =>
                {
                    BumpPlayerAction(player);
                    self = player.Walk.Position(at);
                    aim = recipient.Walk.Position(at);
                    player.Walk.Order(self.X, self.Y, at);
                }, out var cooldownUse, requestedAt: requestedAt, admit: ravenous
                    ? () => FindRavenousCorpseLocked(player, recipient.Walk.Position(ProjectileWorldTime(player)), use.TargetId) is not null
                    : detonateDead ? () =>
                    {
                        double t = ProjectileWorldTime(player);
                        return DetonateDeadCorpseInReachLocked(player, use.SkillId, gem.Effect,
                            player.Walk.Position(t), recipient.Walk.Position(t), use.TargetId, t);
                    }
                    : null))
            {
                if (ravenous) await SendPlayerMana(player, "Ravenous: skill refused, cost back");
                else if (detonateDead) await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
                return;
            }
            bool acknowledged = false;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, self.X, self.Y, aim.X, aim.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player skill 0x{use.SkillId:x4} cast on player 0x{use.TargetId:x} at ({aim.X}, {aim.Y})",
                still: () => acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                    () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? true));
            if (!acknowledged) return;
            await SendNativeCooldownRefresh(player);
            await CastGemSkill(player, use.SkillId, self, aim, use.TargetId, sequence: use.Sequence,
                actionToken: cooldownUse?.ActionToken, cooldownUse: cooldownUse);
            return;
        }
        if (SkillsFor(player).IsGemSkill(use.SkillId) && await AnimateObject(player, use, requestedAt)) return;
        if (player.Instance.Ground.Get(use.TargetId) is { } ground)
        {
            if (await GameEvents.AnyGroundItemUse(player, use.TargetId, ground, use, requestedAt)) return;
            await PickUpGroundItem(player, use.TargetId, ground, use, requestedAt);
            return;
        }
        if (use.SkillId == 0x266 && player.Instance.Ground.WasTaken(use.TargetId))
        {
            await Send(player, [], $"remove stale ground label 0x{use.TargetId:x}", atGate: () =>
                player.Instance.Ground.WasTaken(use.TargetId) ? InstanceProtocol.RemoveObject(use.TargetId) : null);
            return;
        }
        // Objects of a module or mod.
        if (await GameEvents.AnyObjectUse(player, use, requestedAt)) return;
        if (use.TargetId == WaypointCatalog.ObjectId && InstanceEvents.RunAreaWaypoint(player, player.Layout.Waypoint) is { } waypoint)
        {
            await UseWaypoint(player, use, waypoint, requestedAt);
            return;
        }
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(use.TargetId);
        if (npc is not null)
        {
            await TalkToNpc(player, use, npc, requestedAt);
            return;
        }
        if (player.StashObject != 0 && use.TargetId == player.StashObject)
        {
            await OpenStash(player, use, requestedAt);
            return;
        }
        if (player.GuildStashObject != 0 && use.TargetId == player.GuildStashObject)
        {
            await OpenGuildStash(player, use, requestedAt);
            return;
        }
        var (transitionId, transition) = player.Layout.AreaTransitions.FirstOrDefault(e => e.Id == use.TargetId);
        if (transition is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 use object {use} (not an area transition)");
            return;
        }
        transition = KitavaActTen.PortalFor(player, transition);
        ushort dest = transition.DestinationHash16;
        bool disabled = TransitionDisabled(player, transition);
        // A quest can close an exit: The Twilight Strand's way into Lioneye's Watch needs Hillock dead (a1q1).
        if ((!TransitionShown(player, transitionId, transition) && !MalachaiEncounter.AllowCoreGate(player, transition))
            || !CampaignTransitionUsable(player, transition)
            || MalachaiEncounter.IsGateLocked(player, transition)
            || DaressoKaomEncounters.PitGateLocked(player, transition)
            || disabled)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 area transition 0x{use.TargetId:x} to {AreaTransitionCatalog.IdOf(dest)}: closed " +
                (disabled ? "(disabled until its encounter ends)"
                    : $"(quest flag {TransitionFlag(player, transition)})"));
            return;
        }
        // The client walks to the area transition first; follow it and act once the player is there (a move meanwhile cancels).
        if (!TryBeginObjectWalk(player, requestedAt, transition.GridX, transition.GridY, AreaTransitionObjectSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 area transition 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        // Revalidate after walking: a quest flag may have closed the exit, or the layout entry may have been replaced.
        var currentTransition = player.Layout.AreaTransitions.FirstOrDefault(e => e.Id == transitionId);
        if (currentTransition.Transition is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} area transition 0x{use.TargetId:x} vanished while walking");
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
            return;
        }
        transition = KitavaActTen.PortalFor(player, currentTransition.Transition);
        dest = transition.DestinationHash16;
        disabled = TransitionDisabled(player, transition);
        if ((!TransitionShown(player, transitionId, transition) && !MalachaiEncounter.AllowCoreGate(player, transition))
            || !CampaignTransitionUsable(player, transition)
            || MalachaiEncounter.IsGateLocked(player, transition)
            || DaressoKaomEncounters.PitGateLocked(player, transition)
            || disabled)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} area transition 0x{use.TargetId:x}"
                + $" to {AreaTransitionCatalog.IdOf(dest)} closed while walking" +
                (disabled ? " (disabled until its encounter ends)" : ""));
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
            return;
        }
        // An exit may stand where nobody walks: The Flooded Depths' boat floats 14 cells from the nearest floor, and
        // Craiceann's Cove's crab_entrance sits 20 cells into rock (reached from its nearest walkable cell, where its pair
        // also puts an arriving player).
        if (!PlayerWalk.InReach(stop, (transition.GridX, transition.GridY), AreaTransitionObjectSize, player.Layout.Walkable)
            && !PlayerWalk.InWalkUpRange(stop, player.Layout.Near((transition.GridX, transition.GridY)), AreaTransitionObjectSize))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} area transition 0x{use.TargetId:x} out of reach from ({stop.X}, {stop.Y})");
            return;
        }
        if (PromenadeGarden.Entrance(player.Layout, transition))
        {
            if (!PromenadeGarden.Unlocked(player))
            {
                await PromenadeGarden.Locked(player);
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, action));
                return;
            }
            await CampaignDoors.OpenGardenDoor(player, action);
            if (!PlayerActionCurrent(player, action)) return;
        }
        if (await UseLinkedAreaGate(player, transition, action)) return;
        // A gate within the area (a map's boss arena): next to its pair, in the same instance.
        if (transition.TeleportTo is { } pair)
        {
            var (tx, ty) = GateArrival(player.Layout, transition);
            using (ProjectileMutation(player))
            {
                if (!PlayerActionCurrent(player, action)) return;
                player.Walk.Teleport(tx, ty, ProjectileWorldTime(player));
                RememberLocalGateCheckpoint(player, transition, stop, (tx, ty));
            }
            await SendTransitionFade(player, (tx, ty), $"the gate 0x{use.TargetId:x}");
            if (await SendWorldRecord(player, player.Id, () => InstanceProtocol.Teleport(player.Id, tx, ty, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 player through the gate 0x{use.TargetId:x} to ({tx}, {ty}), destination gate at ({pair.X}, {pair.Y})",
                still: () => PlayerActionCurrent(player, action)))
                await GameEvents.RunLocalGateUsed(player);
            return;
        }
        bool labyrinthEntry = player.Layout.Id == LabyrinthDay.Plaza && transition.SourceType == LabyrinthDay.Entrance;
        // A Labyrinth run's ways are not instance-choosable: each room is its own instance and only LabyrinthDay.Transfer
        // keeps the run and the day's node. A room exit taken through the chooser ends the run and drops the player in an
        // unrelated room.
        bool labyrinthWay = labyrinthEntry || LabyrinthDay.DifficultyOf(player.Layout.Id) is not null;
        if (use.Ctrl && !labyrinthWay)
        {
            await ShowInstances(player, dest, atWaypoint: false,
                arrivalEntrance: AreaTransitionCatalog.PairedEntrance(player.Layout.Hash, dest, transition.Entrance));
            return;
        }
        // A Labyrinth run's ways (the plaza's way in, its rooms' exits): each room its own instance (LabyrinthDay.Transfer).
        var transfer = LabyrinthDay.Transfer(CharacterName(player), player.Layout.Id, player.Seed, transition.SourceType, dest,
            AreaTransitionCatalog.IdOf(dest), transition.Entrance, player.LabyrinthEntry);
        if (labyrinthEntry && transfer is null) return;
        transfer ??= new PendingTransfer(dest, 0, false)
        { ArrivalEntrance = AreaTransitionCatalog.PairedEntrance(player.Layout.Hash, dest, transition.Entrance) };
        await ChangeArea(player, transfer, use.ToString());
    }

    public const string MapTrialComplete = "map_labyrinth_trial_complete";

    static bool IsMapTrial(string area) => LabyrinthTrials.For(area) is { } trial && LabyrinthTrials.Tier(trial) == 4;

    static bool IsMapTrialReturn(Player player, AreaTransitionObject gate) =>
        gate.SourceType == LabyrinthTrials.MapTrialReturnGate
        || gate.SourceType == LabyrinthTrials.MapTrialGate && IsMapTrial(player.Layout.Id);

    static CustomReturnOrigin? MapTrialOrigin(Player player) =>
        CustomReturnOrigins.GetValueOrDefault((player.Layout.Hash, player.InstanceNumber)) is { PlaceEntrancePortal: false } origin
            ? origin : null;

    internal static void PrepareMapTrialReturn(Player player)
    {
        if (MapTrialOrigin(player) is not { } origin) return;
        CustomReturnInstanceKeys.GetValue(player.Instance, _ => new CustomReturnKey(player.Layout.Hash, player.InstanceNumber));
        foreach (var (id, gate) in player.Layout.AreaTransitions.Where(g => IsMapTrialReturn(player, g.Transition)).ToArray())
            player.ReplaceAreaTransition(id, gate with { DestinationHash16 = origin.Area });
    }

    sealed class LinkedAreaVisit
    {
        public ulong TrialInstance;
        public TaskCompletionSource<ulong>? InFlight;
    }

    static readonly Store<InstanceState, System.Collections.Concurrent.ConcurrentDictionary<ushort, LinkedAreaVisit>> LinkedAreaVisits = new();

    static async Task<bool> UseLinkedAreaGate(Player player, AreaTransitionObject gate, int action)
    {
        if (IsMapTrialReturn(player, gate))
        {
            if (MapTrialOrigin(player) is not { } origin) return true;
            bool gone = origin.Instance != 0 && await AreaInstances.Gone(player, origin.Area, origin.Instance);
            if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            PendingTransfer transfer;
            if (!gone)
                transfer = new PendingTransfer(origin.Area, origin.Instance, false, ArriveAt: (origin.X, origin.Y));
            else if (MapDevices.IsMapArea(origin.Area))
            {
                await Send(player, InstanceChat.ChatLine("The map instance has expired."), "map trial return fallback");
                transfer = ExpiredMapFallbackTransfer(player);
            }
            else
                transfer = new PendingTransfer(origin.Area, 0, false, AtSpawn: true);
            await ChangeArea(player, transfer, "return from the map Labyrinth trial");
            return true;
        }

        if (gate.SourceType != LabyrinthTrials.MapTrialGate || player.InstanceNumber == 0) return false;
        ushort destination = gate.DestinationHash16;
        // The trial has no map run of its own. Keep the opener's chance with the shared return
        // origin, so another player can trigger the plaque after the opener has left.
        var mods = MapModsOf(player);
        int upgrade = mods?.Get(Stat.MapLabyrinthTrialGivesUpgradedOffering) > 0 ? 100
            : mods?.Get(Stat.MapUpgradeLabyrinthTrialChancePct) ?? 0;
        var visit = LinkedAreaVisits.GetValue(player.Instance, _ => new()).GetOrAdd(destination, _ => new());
        ushort parentArea = player.Layout.Hash;
        ulong parentInstance = player.InstanceNumber;
        (int X, int Y) returnAt = player.Layout.Walkable?.Invoke(gate.GridX, gate.GridY) == false
            ? player.Layout.Near((gate.GridX, gate.GridY))
            : (gate.GridX, gate.GridY);

        while (true)
        {
            if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;

            ulong existing;
            TaskCompletionSource<ulong>? pending;
            TaskCompletionSource<ulong>? created = null;
            lock (visit)
            {
                existing = visit.TrialInstance;
                pending = visit.InFlight;
                if (existing == 0 && pending is null)
                {
                    created = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    visit.InFlight = created;
                }
            }

            if (existing != 0)
            {
                if (await AreaInstances.Gone(player, destination, existing))
                {
                    await Send(player, InstanceChat.ChatLine("The instance has expired."), "linked area entry unavailable");
                    return true;
                }
                if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                    return true;
                await ChangeArea(player, new PendingTransfer(destination, existing, New: false), "enter the map Labyrinth trial");
                return true;
            }

            if (pending is not null)
            {
                await pending.Task;
                continue;
            }

            void CompleteInFlight(ulong instanceId)
            {
                lock (visit)
                {
                    if (instanceId != 0 && visit.TrialInstance == 0)
                        visit.TrialInstance = instanceId;
                    if (ReferenceEquals(visit.InFlight, created))
                        visit.InFlight = null;
                }
                created!.TrySetResult(instanceId);
            }

            bool handedOff = false;
            try
            {
                if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                    return true;
                var transfer = new PendingTransfer(destination, 0, New: true)
                {
                    Done = response =>
                    {
                        ulong inst = response.Ok ? response.Instance : 0;
                        if (inst != 0)
                            RecordCustomReturnOrigin(destination, inst, parentArea, parentInstance,
                                returnAt.X, returnAt.Y, placeEntrancePortal: false, trialUpgradeChance: upgrade);
                        CompleteInFlight(inst);
                    },
                };
                _ = player.Connection.Ended.Task.ContinueWith(_ => CompleteInFlight(0), TaskScheduler.Default);
                handedOff = true;
                await ChangeArea(player, transfer, "enter the map Labyrinth trial");
                return true;
            }
            catch
            {
                CompleteInFlight(0);
                throw;
            }
            finally
            {
                if (!handedOff || player.Closed || player.Character.HardcoreDeathRecorded)
                    CompleteInFlight(0);
            }
        }
    }

    static bool GroundPlaceableGemSkill(Player player, ushort skillId, uint targetId)
    {
        if (skillId == 0x266 || !SkillsFor(player).IsGemSkill(skillId)) return false;
        var supported = SupportedSkill(player, skillId);
        return supported.Effect >= 0 && (IsTotemSkill(player, skillId) || PlacedKind(supported) is (true, _) or (_, true)
            || IsBaseChainHook(SkillsFor(player).EffectId(supported.Effect))
                && player.ProjectileRuntime is ProjectileSession session && session.AvailableHydrosphere()?.Id == targetId);
    }

    internal static (int X, int Y)? ResolveObjectAimCell(Player player, uint targetId, SpawnedMonster? monster, double now)
    {
        if (monster is not null) return monster.Walk.Position(now);
        if (player.ProjectileRuntime is ProjectileSession runtime && runtime.AvailableHydrosphere() is { } orb && orb.Id == targetId)
            return orb.Position;
        if (targetId == player.Id) return player.Walk.Position(now);
        if (player.Instance.Player(targetId) is { } peer) return peer.Walk.Position(now);
        if (player.Totems.All.FirstOrDefault(t => t.Id == targetId) is { } totem) return totem.At;
        if (player.Placed.All.TryGetValue(targetId, out var placed)) return placed.At;
        if (player.Instance.Ground.Get(targetId) is { } ground) return (ground.GridX, ground.GridY);
        if (targetId == WaypointCatalog.ObjectId && InstanceEvents.RunAreaWaypoint(player, player.Layout.Waypoint) is { } waypoint) return (waypoint.GridX, waypoint.GridY);
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(targetId);
        if (npc is not null) return (npc.X, npc.Y);
        if (player.Layout.AreaTransitions.FirstOrDefault(e => e.Id == targetId).Transition is { } transition)
            return (transition.GridX, transition.GridY);
        if (player.StationaryPosition(targetId) is { } stationary) return stationary;
        lock (player.QuestObjects)
            if (player.QuestObjects.TryGetValue(targetId, out var quest)) return (quest.At.X, quest.At.Y);
        lock (player.MapPortals)
            if (player.MapPortals.TryGetValue(targetId, out var map)) return (map.X, map.Y);
        if (player.ReturnPortal is { } portal && portal.Id == targetId) return (portal.X, portal.Y);
        if (player.BackPortal is { } back && back.Id == targetId) return (back.X, back.Y);
        if (player.Area.Objects.StaticPosition(targetId, StationaryCollision.StaticPositionedTypes) is { } scenery) return scenery;
        foreach (var owner in player.Instance.PlayersExcept(player.Id))
        {
            if (!ReferenceEquals(owner.Area, player.Area)) continue;
            if (owner.Placed.All.TryGetValue(targetId, out var otherPlaced)) return otherPlaced.At;
            if (owner.Totems.All.FirstOrDefault(t => t.Id == targetId) is { } otherTotem) return otherTotem.At;
        }
        return null;
    }

    static async Task CastGroundPlaceableOnObject(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedMonster? target, double requestedAt)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
        if (gem.Name is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4}: unknown dynamic skill id (action not started)");
            return;
        }
        if (!ProjectilePathAvailable(player, use.SkillId, gem.Effect)) return;
        int action = 0;
        (int px, int py) = (0, 0);
        if (ResolveObjectAimCell(player, use.TargetId, target, requestedAt) is not { } aim) return;
        CooldownUseTicket? cooldownUse = null;
        void StartAction()
        {
            bool lockstep = player.Connection.LockstepClient;
            double at = Math.Max(requestedAt, ProjectileWorldTime(player));
            double actionAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start : at;
            if (lockstep) StepWalkers(player, actionAt);
            CancelMeleeRepeats(player, at);
            action = BumpPlayerAction(player);
            (px, py) = player.Walk.Position(actionAt);
            if (target is not null) aim = target.Walk.Position(actionAt);
            if (lockstep) player.Walk.Cancel(actionAt);
            else player.Walk.Order(px, py, at);
            SetChannelSkill(player, use.SkillId, actionAt);
            player.ChannelSkillSequence = use.Sequence;
        }
        if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
            CooldownForSkill(player, use.SkillId), false, StartAction, out cooldownUse, requestedAt: requestedAt)) return;
        bool projectileRuntime = UsesProjectileRuntime(gem.Effect);
        Task<bool>? castTask = projectileRuntime ? CastGemSkill(player, use.SkillId,
            (px, py), aim, sequence: use.Sequence, actionToken: cooldownUse?.ActionToken ?? action, cooldownUse: cooldownUse) : null;
        if (castTask is { IsCompletedSuccessfully: true, Result: false }) return;
        bool acknowledged = false;
        await SendWorldRecords(player, player.Id, () => [InstanceProtocol.ActionStarted(player.Id, px, py, aim.X, aim.Y,
                use.SkillId, use.Sequence, use.Flags), InstanceProtocol.ActionEnded(player.Id)],
            $"0x01ab player skill 0x{use.SkillId:x4} {gem.Name} on object 0x{use.TargetId:x} as ground cast at ({aim.X}, {aim.Y}) from ({px}, {py}) (t={AreaTime(player):0.000})",
            still: () => acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action)));
        if (acknowledged) await SendNativeCooldownRefresh(player);
        if (!projectileRuntime && !acknowledged) return;
        if (cooldownUse?.Current(player) == false) return;
        if (!projectileRuntime) _ = CastGemSkill(player, use.SkillId, (px, py), aim, sequence: use.Sequence,
            actionToken: cooldownUse?.ActionToken ?? action, cooldownUse: cooldownUse);
    }

    // karui_fortress_01/02: miniboss.arm has two bridges in one graph node. Its four telepad
    // points are in file order: arena, exterior, arena, exterior. Each pair belongs to one bridge.
    internal static void PrepareKaruiBridgeGates(Player player)
    {
        var layout = player.Layout;
        if (layout.Id != "2_6_5" || layout.Level is not { } level) return;
        var room = level.Records.SelectMany(r => r.Rooms).FirstOrDefault(r =>
            r.Room.Path.Equals("Metadata/Terrain/Act6/Area5/Rooms/miniboss.arm", StringComparison.OrdinalIgnoreCase));
        if (room is null) return;
        var pads = room.Room.Points.Where(p => p.Name == "telepad").Select(p =>
        {
            var (x, y) = GameServer.Data.Terrain.Generation.Orientation.Map(room.Orientation, (int)p.X, (int)p.Y,
                room.Room.Width * 23, room.Room.Height * 23);
            return (X: room.X * 23 + x, Y: room.Y * 23 + y);
        }).ToArray();
        var gates = layout.AreaTransitions.Where(g => g.Transition.TeleportTo.HasValue
            && g.Transition.Model?.Contains("/swamp_longbridge_v01_01_area_transition", StringComparison.OrdinalIgnoreCase) == true).ToArray();
        if (pads.Length != 4 || gates.Length != 4) return;
        var at = pads.Select(p => gates.MinBy(g => Dist(p, (g.Transition.GridX, g.Transition.GridY)))).ToArray();
        if (at.Select(g => g.Id).Distinct().Count() != pads.Length) return;
        uint? keep = gates.Select(g => g.Transition.Label).FirstOrDefault(label => label.HasValue);
        for (int i = 0; i < pads.Length; i++)
        {
            bool entering = i % 2 == 1;
            var (id, gate) = at[i];
            var destination = pads[entering ? i - 1 : i + 1];
            player.ReplaceAreaTransition(id, gate with { TeleportTo = destination, Label = entering ? keep : null });
        }
    }

    // Arakaali's return gate and telepad are on the balcony outside her closed web. Until the encounter's scripted
    // entrance is modelled, the arena entrance must land on the boss room's floor, rather than beside that return gate.
    // Use the placed room's footprint so every seed and orientation supplies its own coordinates.
    // S→C 0xcb with s seconds queues a move on the client (FUN_14218ba10): the screen darkens over 0.8 s, the move
    // lands after 2 s of world time, then the screen clears over 1.6 s (FUN_141659f70), so one alone stays black for
    // 1.2 s. A second one sent right after replaces the darkening's length while it has not begun (FUN_1410c3720), so:
    // the first (the move) clears from 2 × 0.18 = 0.36 s to 0.65 s, the second darkens over 0.8 × 0.25 = 0.2 s, and its own
    // end (0.5 s) falls in the clearing, where it starts no other (traced live). The teleport goes once the screen is black
    // (0.2 s): it applies at a frame's end, so one sent at the move's end landed while the screen was clearing.
    // Not measured against GGG's.
    const float TransitionMoveSeconds = 0.18f, TransitionDarkenSeconds = 0.25f;

    /// <summary>The screen's fade as the player goes through a way within the area (a gate, a trial's return portal):
    /// S→C 0xcb with its fade bit, then a wait for the screen to go black, so the teleport sent next lands while it is.</summary>
    public static async Task SendTransitionFade(Player player,
        (int X, int Y) to, string through)
    {
        await Send(player, [.. InstanceProtocol.FadeMove(player.Id, to.X, to.Y, TransitionMoveSeconds),
                .. InstanceProtocol.FadeMove(player.Id, to.X, to.Y, TransitionDarkenSeconds)],
            $"0x00cb fade through {through} to ({to.X}, {to.Y}), {TransitionMoveSeconds} s and {TransitionDarkenSeconds} s");
        double until = AreaTime(player) + 0.8 * TransitionDarkenSeconds;
        while (!player.Closed && AreaTime(player) < until) await AreaDelay(player, 0.016);
    }

    /// <summary>Fades the screen to black while briefly locking player actions (0x00bb + 0x00cb), commits
    /// <see cref="PlayerWalk.Teleport"/> and emits S→C 0x01b7 under black, then lifts the action freeze.</summary>
    public static async Task<bool> FadeTeleportPlayer(Player player, (int X, int Y) to, string through,
        Func<bool>? still = null, bool freeze = true)
    {
        if (player.Closed || player.LeavingArea) return false;
        if (freeze)
            await Send(player, InstanceProtocol.FreezeActions(true), $"0x00bb freeze actions for {through}");
        try
        {
            await SendTransitionFade(player, to, through);
            if (player.Closed || player.LeavingArea || (still is not null && !still())) return false;
            using (ProjectileMutation(player))
                player.Walk.Teleport(to.X, to.Y, ProjectileWorldTime(player));
            // A server-driven traveller has no socket acknowledgement. Its guarded
            // projection still commits the same move and must keep its return portal.
            bool simulated = false;
            bool sent = await SendWorldRecord(player, player.Id, () =>
            {
                simulated = !player.HasClient;
                return InstanceProtocol.Teleport(player.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            }, $"0x01b7 player through {through} to ({to.X}, {to.Y})", still: still);
            return sent || simulated;
        }
        finally
        {
            if (freeze && !player.Closed && !player.LeavingArea)
                await Send(player, InstanceProtocol.FreezeActions(false), $"0x00bb unfreeze actions after {through}");
        }
    }

    /// <summary>Schedules <see cref="SendWorldRemoval"/> after <paramref name="delaySeconds"/> of area time so a closing
    /// animation or state transition plays on the client before the entity disappears.</summary>
    public static void RemoveAfterDelay(Player player, uint entityId, double delaySeconds, string? log = null)
    {
        if (entityId == 0 || player.Closed || player.LeavingArea) return;
        var area = player.Area;
        var instance = player.Instance;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (delaySeconds > 0) await AreaDelay(player, delaySeconds);
                if (!CurrentGameWork || player.Closed || player.LeavingArea
                    || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance)) return;
                await SendWorldRemoval(player, entityId, log ?? $"0x02bd remove 0x{entityId:x} after animation",
                    still: () => CurrentGameWork && !player.Closed && !player.LeavingArea
                        && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    // Resurrect at Checkpoint sends two 0x00cb FadeMove messages (with 0x0055 hide death screen in the same write):
    // the second replaces FadeToBlack's duration (0.8 * 0.66 = 0.528 s) while the first fires FadeFromBlack
    // (1.6 * 0.25 = 0.40 s) at 2 * 0.25 = 0.50 s. Because 0.528 s > 0.50 s, FadeController+0x24 (checked by
    // DrawMiniLifeBars at 0x140222829) never drops to 0 between fade-in and fade-out, preventing the local player's
    // overhead healthbar from flickering over the black screen. The client skips the move body in 0x14218b898, so
    // the second entry's later expiry is a no-op.
    const float ResurrectMoveSeconds = 0.25f, ResurrectDarkenSeconds = 0.66f;
    const double ResurrectReviveDelaySeconds = 0.46;

    /// <summary>Hides the death screen and darkens continuously into the fade-out without letting FadeController+0x24
    /// drop to zero between darken and clear, waiting until the screen is dark before reviving and teleporting.</summary>
    public static async Task SendResurrectFade(Player player, (int X, int Y) to)
    {
        await Send(player, [.. InstanceProtocol.DeathScreen(0x02),
                .. InstanceProtocol.FadeMove(player.Id, to.X, to.Y, ResurrectMoveSeconds),
                .. InstanceProtocol.FadeMove(player.Id, to.X, to.Y, ResurrectDarkenSeconds)],
            $"0x0055 hide death screen + 0x00cb resurrect fade to ({to.X}, {to.Y}), {ResurrectMoveSeconds} s and {ResurrectDarkenSeconds} s");
        double until = AreaTime(player) + ResurrectReviveDelaySeconds;
        while (!player.Closed && AreaTime(player) < until) await AreaDelay(player, 0.016);
    }

    public static (int X, int Y) GateArrival(AreaLayout layout, AreaTransitionObject transition)
    {
        if (transition.TeleportTo is not { } pair) throw new ArgumentException("The transition is not an intra-area gate.", nameof(transition));
        // Abberath seals the door over the arrival pad on aggro, even after the teleport has been sent.
        // Land inside the arena, towards its other pad, beyond the closed door's 34-cell footprint.
        if (layout.Id == AbberathEncounter.Area && transition.TeleportNumber is 1 or 5)
        {
            foreach (var (_, exit) in layout.AreaTransitions)
            {
                if (exit.TeleportNumber != transition.TeleportNumber + 2) continue;
                var inside = (X: pair.X + 40 * Math.Sign(exit.GridX - pair.X), pair.Y);
                if (layout.WalkableFor(inside.X, inside.Y, 2)) return inside;
                break;
            }
        }
        if (layout.Id == "2_7_12_2" && transition.SourceType == "Metadata/QuestObjects/BossArenaEntranceTransition"
            && layout.Level?.Records.SelectMany(r => r.Rooms).LastOrDefault(r =>
                r.Room.Path.EndsWith("/boss.arm", StringComparison.OrdinalIgnoreCase)
                && pair.X >= r.X * 23 && pair.X < (r.X + r.Width) * 23
                && pair.Y >= r.Y * 23 && pair.Y < (r.Y + r.Height) * 23) is { } room)
        {
            var centre = (X: room.X * 23 + room.Width * 23 / 2, Y: room.Y * 23 + room.Height * 23 / 2);
            if (layout.WalkableFor(centre.X, centre.Y, 1)) return centre;
            var near = layout.Near(centre);
            if (near.X >= room.X * 23 && near.X < (room.X + room.Width) * 23
                && near.Y >= room.Y * 23 && near.Y < (room.Y + room.Height) * 23 && layout.WalkableFor(near.X, near.Y, 1)) return near;
        }
        var arrival = layout.Near(pair);
        if (layout.WalkableFor(arrival.X, arrival.Y, 1)) return arrival;
        // A gate whose pair has no walkable cell within reach (an arena door the layout placed away from the floor) would
        // teleport the player into geometry, where the client's own escape only steps to open neighbours: stay on the side
        // they came from — the nearest walkable cell to the gate they used — and only then on the gate's own cell, which
        // is the gate object itself and blocked.
        var own = layout.Near((transition.GridX, transition.GridY));
        return layout.WalkableFor(own.X, own.Y, 1) ? own : (transition.GridX, transition.GridY);
    }

    // Reverse ClientStrings lookup (HASH32 -> Id) used to classify intra-area transition labels without hardcoding hashes.
    static Dictionary<uint, string> ClientStringKeys = new();

    public static void LoadLocalCheckpointData()
    {
        var map = new Dictionary<uint, string>();
        foreach (var row in ClientTables.TableOrEmpty("ClientStrings"))
            if (row.Text("Id") is { } id && row.LongOrNull("HASH32") is long h && h is >= 0 and <= uint.MaxValue)
                map.TryAdd((uint)h, id);
        ClientStringKeys = map;
    }

    sealed class InstanceCheckpoints
    {
        readonly object gate = new();
        readonly Dictionary<string, (int X, int Y)> byCharacter = new(Saves.SaveNames);
        readonly ConditionalWeakTable<Player, BoxedPoint> byPlayer = new();
        sealed record BoxedPoint((int X, int Y) At);

        public void Set(Player player, (int X, int Y) point)
        {
            lock (gate)
            {
                if (!string.IsNullOrEmpty(player.Character.Name))
                    byCharacter[player.Character.Name] = point;
                else
                    byPlayer.AddOrUpdate(player, new(point));
            }
        }

        public (int X, int Y)? Get(Player player)
        {
            lock (gate)
            {
                if (!string.IsNullOrEmpty(player.Character.Name))
                    return byCharacter.TryGetValue(player.Character.Name, out var at) ? at : null;
                return byPlayer.TryGetValue(player, out var boxed) ? boxed.At : null;
            }
        }

        public void Clear(Player player)
        {
            lock (gate)
            {
                if (!string.IsNullOrEmpty(player.Character.Name))
                    byCharacter.Remove(player.Character.Name);
                else
                    byPlayer.Remove(player);
            }
        }
    }

    static readonly RuleTable<InstanceState, InstanceCheckpoints> LocalGateCheckpoints = new();

    /// <summary>Updates the player's in-instance checkpoint when crossing an intra-area transition: entering a boss room
    /// or combat arena records the walkable exterior cell just outside the entrance gate; leaving an arena or moving
    /// into a passageway/corridor/hub records the walkable arrival cell so the checkpoint never stays inside a boss room.</summary>
    public static void RememberLocalGateCheckpoint(Player player, AreaTransitionObject transition,
        (int X, int Y) departure, (int X, int Y) arrival, bool allowUnpaired = false)
    {
        if (player.Instance is not { } instance) return;
        var layout = player.Layout;
        if (InTown(player) || HideoutCatalog.ByArea(layout.Hash) is not null) return;
        bool isFeatureLink = transition.Feature is not null;
        bool isHideoutClaim = !isFeatureLink && transition.TeleportTo is not null
            && AreaTransitionCatalog.IdOf(transition.DestinationHash16) is { } claimAreaId
            && HideoutCatalog.ClaimForClaimArea(claimAreaId) is not null;
        if (!isFeatureLink && !isHideoutClaim && ((!allowUnpaired && transition.TeleportTo is null) || transition.DestinationHash16 != layout.Hash))
            return;

        bool enteringArena = IsEnteringArena(player, transition, departure, arrival);
        var preferred = enteringArena ? departure : arrival;
        var fallback = enteringArena ? (transition.GridX, transition.GridY) : (transition.TeleportTo ?? arrival);
        // The checkpoint never lands in a boss room. When the side it would take is one (a departure inside an arena the
        // label or the source type still calls an entrance, an arrival inside one), the other side of the gate is taken
        // rather than dropping the update and leaving the checkpoint where it was.
        // Olmec's Sanctum wing rooms (map_legends_miniboss_1..4.arm) contain both the exterior vestibule and the arena,
        // so entering a wing keeps its verified exterior departure cell even though it lies inside the room bounds.
        bool keepWingVestibule = OlmecsSanctum.IsWingEntrance(layout, transition);
        (int X, int Y)? cell = VerifiedWalkableCheckpointCell(layout, preferred, fallback, player.Barrier);
        if (!keepWingVestibule && cell is not null && IsBossArenaRoom(layout, RoomAt(layout, cell.Value)))
        {
            var other = enteringArena ? (transition.TeleportTo ?? arrival) : departure;
            cell = VerifiedWalkableCheckpointCell(layout, other, other, player.Barrier);
            if (cell is null || IsBossArenaRoom(layout, RoomAt(layout, cell.Value))) return;
        }
        if (cell is not null) LocalGateCheckpoints.GetOrCreateValue(instance).Set(player, cell.Value);
    }

    /// <summary>The player's current intra-area gate checkpoint in this instance, verified walkable on the layout, or null.</summary>
    public static (int X, int Y)? LocalGateCheckpointOf(Player player)
    {
        if (player.Instance is not { } instance
            || !LocalGateCheckpoints.TryGetValue(instance, out var table)
            || table.Get(player) is not { } point)
            return null;
        return VerifiedWalkableCheckpointCell(player.Layout, point, point, player.Barrier);
    }

    /// <summary>Clears the player's in-instance intra-area gate checkpoint (used on non-portal arrival and when newly
    /// activating the area's waypoint).</summary>
    public static void ClearLocalGateCheckpoint(Player player)
    {
        if (player.Instance is { } instance && LocalGateCheckpoints.TryGetValue(instance, out var table))
            table.Clear(player);
    }

    /// <summary>Resolves where "Resurrect at Checkpoint" revives within the current area: the last intra-area gate
    /// checkpoint when set (e.g. just outside a boss arena's entrance), else the activated waypoint, else the arrival point.</summary>
    public static (int X, int Y, string Reason) ResolveCheckpoint(Player player, bool inTown)
    {
        bool activated;
        lock (player.Character.Waypoints)
            activated = WaypointCatalog.Areas.Find(player.Layout.Hash) is { } entry && player.Character.Waypoints.Contains(entry.Id);
        var gateCheckpoint = !inTown ? LocalGateCheckpointOf(player) ?? ShakariEncounter.CheckpointOf(player) : null;
        if (gateCheckpoint is { } checkpoint)
            return (checkpoint.X, checkpoint.Y, "the last local gate");
        var (x, y) = player.Layout.Checkpoint(activated);
        return (x, y, activated && player.Layout.Waypoint is not null ? "the activated waypoint" : "the arrival point");
    }

    static bool IsEnteringArena(Player player, AreaTransitionObject transition, (int X, int Y) departure, (int X, int Y) arrival)
    {
        var layout = player.Layout;

        // ExtraTerrainFeatures links (Sacred Grove, Betrayal Lab, Expedition side areas): entering the sub-area keeps
        // checkpoint outside its portal; returning to the main area lands outside its portal.
        if (transition.Feature is not null)
            return transition.DestinationHash16 != layout.Hash
                || (InFeatureSubArea(layout, arrival) && !InFeatureSubArea(layout, departure));

        // Discoverable hideout claim sub-area doorways (Hideout*_Claim): entering keeps checkpoint outside the doorway.
        if (transition.TeleportTo is not null
            && AreaTransitionCatalog.IdOf(transition.DestinationHash16) is { } claimDestId
            && HideoutCatalog.ClaimForClaimArea(claimDestId) is not null)
            return true;

        if (OlmecsSanctum.IsWingReturn(layout, transition)) return false;
        if (OlmecsSanctum.IsWingEntrance(layout, transition)) return true;

        // Explicit return / exit objects always land on the exterior side.
        if (transition.SourceType is
            "Metadata/QuestObjects/Piety/PietyArenaPortal2"
            or "Metadata/QuestObjects/Piety/PietyArenaPortal2Blue"
            or "Metadata/QuestObjects/Act4/MalachaiDepthsReturn"
            or "Metadata/QuestObjects/Act9/MalachaiDepthsReturn"
            or "Metadata/MiscellaneousObjects/PortalToggleable")
            return false;

        // Explicit boss arena entrance objects always enter a boss room.
        if (transition.SourceType is
            "Metadata/QuestObjects/BossArenaEntranceTransition"
            or "Metadata/QuestObjects/Piety/PietyArenaPortal1"
            or "Metadata/QuestObjects/Piety/PietyArenaPortal1Blue"
            or "Metadata/Terrain/Mountain/Belly/Objects/BellyArenaTransition"
            or "Metadata/QuestObjects/Act9/HarvestFinalBossTransition")
            return true;

        // Labelled transitions (ClientStrings key from transition.Label). %areaname% produces Label == null.
        string? labelKey = transition.Label is uint hash && ClientStringKeys.TryGetValue(hash, out var key) ? key : null;
        if (labelKey is not null)
        {
            if (labelKey is
                "GrandArenaInterior"
                or "AreaTransitionCankerousSoreExit"
                or "MapStairAlternativeSewerOutlet"
                or "MapStairAlternativeLadder"
                or "MapStairAlternativePassage"
                or "MapStairAlternativeTunnel"
                or "AreaTransitionName"
                or "ArenaNameAbberath2"
                or "EternalLaboratoryName"
                or "ObjectDisplayTextAreaTransitionOssuary"
                or "UnholySubBossDomainDoedre"
                or "UnholySubBossDomainMaligaro"
                or "UnholySubBossDomainShavronne")
                return false;
        }

        if (DestinationIsSafeRoomOrReturn(layout, departure, arrival, labelKey))
            return false;

        if (labelKey is not null && (labelKey.Contains("Arena", StringComparison.OrdinalIgnoreCase)
            || labelKey is "AreaTransitionCankerousSoreEntrance" or "PrivateBathEntrance" or "ObjectDisplayTextSanctumLibrary"))
            return true;

        var fromRoom = RoomAt(layout, departure);
        var toRoom = RoomAt(layout, arrival);
        if (toRoom is not null && !ReferenceEquals(fromRoom, toRoom)
            && (IsBossArenaRoom(layout, toRoom) || RoomHasBossSpawnPoint(toRoom)))
            return true;

        // Unlabelled or generic gates (e.g. "Portal" in MapWorldsSanctuary / MapWorldsShrine, or dormant/unrisen bosses):
        // treat as entering a boss room if the destination holds an active or held-back unique/campaign boss.
        return DestinationHasActiveBoss(player, departure, arrival);
    }

    static bool InFeatureSubArea(AreaLayout layout, (int X, int Y) at)
    {
        if (layout.Level is not { } level) return false;
        foreach (var record in level.Records)
            if (record.FeatureRow is not null && record.Rooms.Any(room => RoomContains(room, at)))
                return true;
        return false;
    }

    static bool IsBossArenaRoom(AreaLayout layout, PlacedRoom? room)
    {
        if (room is null) return false;
        string path = room.Room.Path ?? "";
        string file = Path.GetFileNameWithoutExtension(path);
        string tag = room.Room.Tag ?? "";
        if (file.EndsWith("_exit", StringComparison.OrdinalIgnoreCase)
            || file.Contains("entrance", StringComparison.OrdinalIgnoreCase)
            || file.Contains("entry", StringComparison.OrdinalIgnoreCase)
            || !RoomHasBossSpawnPoint(room) && (tag.Contains("entrance", StringComparison.OrdinalIgnoreCase)
                || tag.Contains("entry", StringComparison.OrdinalIgnoreCase)))
            return false;
        // Act 9 The Rotting Core (2_9_10_2): boss_2.arm is the safe Sin/Lilly Black Core hub room, not a boss arena.
        if (layout.Id == DepravedTrinity.Area && file.Equals("boss_2", StringComparison.OrdinalIgnoreCase))
            return false;
        static bool HasToken(string value) =>
            value.Contains("boss", StringComparison.OrdinalIgnoreCase)
            || value.Contains("arena", StringComparison.OrdinalIgnoreCase)
            || value.Contains("pietycircle", StringComparison.OrdinalIgnoreCase)
            || value.Contains("organ_", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ1", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ2", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ3", StringComparison.OrdinalIgnoreCase);
        return HasToken(file) || HasToken(tag);
    }

    static bool RoomHasBossSpawnPoint(PlacedRoom? room)
    {
        if (room is null) return false;
        foreach (var p in room.Room.Points)
        {
            if (string.IsNullOrEmpty(p.Name)) continue;
            if (p.Name.StartsWith("mapboss", StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals("force:mapboss", StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals("ritual_boss_spawn_override", StringComparison.OrdinalIgnoreCase)
                || AreaPopulation.BossPoint(p.Name) is not null)
                return true;
        }
        return false;
    }

    static bool DestinationIsSafeRoomOrReturn(AreaLayout layout, (int X, int Y) departure, (int X, int Y) arrival, string? labelKey)
    {
        // Act 9 The Rotting Core (2_9_10_2): "The Black Core" (MalachaiArenaName1) is the safe Sin/Lilly hub room.
        if (labelKey == "MalachaiArenaName1" && layout.Id == DepravedTrinity.Area)
            return true;

        // Act 6 Shavronne's Tower (2_6_7_2): "The Warden's Chambers" (BrutusArenaName) is the post-fight exit room.
        if (labelKey == "BrutusArenaName" && layout.Id == "2_6_7_2")
            return true;

        var fromRoom = RoomAt(layout, departure);
        var toRoom = RoomAt(layout, arrival);
        if (toRoom is not null && toRoom.Room.Path.EndsWith("_exit.arm", StringComparison.OrdinalIgnoreCase))
            return true;

        // Leaving an explicit boss/arena room back into a non-arena room (e.g. MapWorldsShrine "Portal" out of pietycircle
        // or MapWorldsSanctuary boss -> boss_entrance_01) returns to the exterior checkpoint side.
        if (fromRoom is not null && toRoom is not null && !ReferenceEquals(fromRoom, toRoom)
            && IsBossArenaRoom(layout, fromRoom) && !IsBossArenaRoom(layout, toRoom))
            return true;

        // Multi-phase boss room return: leaving phase 2 (boss2 / boss_2) back to phase 1 (boss1 / boss_1 / map_boss_1),
        // e.g. Act 9 The Oasis (boss2.arm -> boss1.arm), Act 4 The Harvest, or MapWorldsCore (boss_2.arm -> map_boss_1.arm).
        if (fromRoom is not null && toRoom is not null && !ReferenceEquals(fromRoom, toRoom))
        {
            string fromName = Path.GetFileName(fromRoom.Room.Path);
            string toName = Path.GetFileName(toRoom.Room.Path);
            if ((fromName.Equals("boss2.arm", StringComparison.OrdinalIgnoreCase)
                    || fromName.Equals("boss_2.arm", StringComparison.OrdinalIgnoreCase))
                && (toName.Equals("boss1.arm", StringComparison.OrdinalIgnoreCase)
                    || toName.Equals("boss_1.arm", StringComparison.OrdinalIgnoreCase)
                    || toName.Equals("map_boss_1.arm", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    static bool DestinationHasActiveBoss(Player player, (int X, int Y) departure, (int X, int Y) arrival)
    {
        var layout = player.Layout;
        var fromRoom = RoomAt(layout, departure);
        var toRoom = RoomAt(layout, arrival);
        bool distinctRooms = fromRoom is not null && toRoom is not null && !ReferenceEquals(fromRoom, toRoom);
        double now = AreaTime(player);

        static bool IsBossVariety(MonsterCatalog.Variety? variety, MonsterRarity rarity) =>
            rarity == MonsterRarity.Unique || variety?.BossHealthBar == true || BossKits.IsCampaignBoss(variety);

        bool AtDestination((int X, int Y) pos)
        {
            if (distinctRooms) return RoomContains(toRoom!, pos);
            double distToArrival = Dist(pos, arrival);
            return distToArrival <= 120 && distToArrival + 20 < Dist(pos, departure);
        }

        foreach (var monster in player.Area.Monsters.Values)
        {
            if (!monster.Hostile || monster.OwnerId is not null || monster.Dead || monster.Life == 0) continue;
            if (!IsBossVariety(monster.Variety, monster.Rarity)) continue;
            if (AtDestination(monster.Walk.Position(now))) return true;
        }
        if (player.Instance?.World.HeldBackMonsters is { Count: > 0 } heldBack)
        {
            foreach (var held in heldBack)
            {
                if (!held.Hostile || held.Life == 0) continue;
                var variety = Monsters.Find(held.Variety.ToString());
                if (!IsBossVariety(variety, held.Rarity)) continue;
                if (AtDestination((held.X, held.Y))) return true;
            }
        }
        return false;
    }

    static PlacedRoom? RoomAt(AreaLayout layout, (int X, int Y) at)
    {
        if (layout.Level is not { } level) return null;
        PlacedRoom? withDescription = null, any = null;
        foreach (var record in level.Records)
            foreach (var room in record.Rooms)
            {
                if (!RoomContains(room, at)) continue;
                any = room;
                if (room.Descriptions.Count > 0) withDescription = room;
            }
        return withDescription ?? any;
    }

    static bool RoomContains(PlacedRoom room, (int X, int Y) at) =>
        at.X >= room.X * 23 && at.X < (room.X + room.Width) * 23
        && at.Y >= room.Y * 23 && at.Y < (room.Y + room.Height) * 23;

    static (int X, int Y)? VerifiedWalkableCheckpointCell(AreaLayout layout, (int X, int Y) preferred, (int X, int Y) fallbackOrigin,
        IReadOnlySet<(int X, int Y)>? barrier = null)
    {
        bool Valid(int x, int y) =>
            x >= 0 && y >= 0
            && (layout.GridW <= 0 || x < layout.GridW)
            && (layout.GridH <= 0 || y < layout.GridH)
            && layout.WalkableFor(x, y, 1)
            && barrier?.Contains((x, y)) != true;

        if (Valid(preferred.X, preferred.Y)) return preferred;
        // Prefer an adjacent walkable cell on the same side of any thin arena wall before wider radial search.
        for (int r = 1; r <= 5; r++)
            for (int dy = -r; dy <= r; dy++)
                foreach (int dx in new[] { -r, r })
                {
                    if (Valid(preferred.X + dx, preferred.Y + dy)) return (preferred.X + dx, preferred.Y + dy);
                    if (Valid(preferred.X + dy, preferred.Y + dx)) return (preferred.X + dy, preferred.Y + dx);
                }
        var near = layout.Near(preferred);
        if (Valid(near.X, near.Y)) return near;
        if (fallbackOrigin != preferred)
        {
            near = layout.Near(fallbackOrigin);
            if (Valid(near.X, near.Y)) return near;
        }
        return null;
    }

    // The destination's instances (0xae) for the client's instance chooser; its pick (0xaf) changes area.
    public static async Task ShowInstances(Player player, ushort dest, bool atWaypoint,
        int? arrivalEntrance = null)
    {
        if (!ChooserAdmits(dest))
        {
            // A list the client was already shown must not be picked against the refused area's absence.
            player.Chooser = null;
            Console.WriteLine($"[gateway] {player.Connection.Remote} instance chooser refused for 0x{dest:x4} ({AreaTransitionCatalog.IdOf(dest) ?? "?"}): not an area to choose an instance of");
            return;
        }
        // The chooser lists this character's own instances and its party's (InstanceRegistry.VisibleTo).
        var party = GameEvents.ResolvePartyMembers(player).Select(CharacterName).Where(name => name.Length > 0).ToList();
        var list = await InstanceControl.CallAsync(new ControlRequest
        { Op = "list", Ticket = player.Ticket, Area = dest, Party = party.Count > 0 ? party : null });
        var instances = list.Instances ?? [];
        // Realm byte is 1-based into Data/Realms.dat (0x140bbfa6c: index = realm - 1 < Realms.Count = 34; both 0 and
        // the client's unset sentinel 0x23 = 35 fall through to "-"). 1 selects row 0 ("Texas (US)").
        const byte DefaultRealm = 1;
        var entries = instances
            .Select(i => new InstanceTransfer.InstanceListEntry((ulong)i.CreatedUnix, (uint)i.SecondsLeft, DefaultRealm, i.Players)).ToList();
        player.Chooser = new ChooserList(dest, [.. instances.Select(i => i.Id)], atWaypoint, arrivalEntrance);
        await Send(player, InstanceTransfer.InstanceList(dest, entries),
            $"0x00ae instance list for 0x{dest:x4}: {entries.Count} instance(s) [{string.Join(", ", instances.Select(i => $"{i.Id} ({i.SecondsLeft} s left): {string.Join("/", i.Players)}"))}]");
    }

    // A waypoint click (C→S 0x24 on the waypoint, Agents/docs/protocol/16-waypoints.md): walk there, activate it if it is
    // not yet, then open the World panel for travel (S→C 0x7b kind 0). The panel's pick arrives as C→S 0x4d.
    public static async Task UseWaypoint(Player player,
        InstanceTransfer.UseSkillOnObject use, WaypointObject waypoint, double requestedAt)
    {
        if (!TryBeginObjectWalk(player, requestedAt, waypoint.GridX, waypoint.GridY, WaypointObjectSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 waypoint ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        if (!PlayerWalk.InWalkUpRange(stop, (waypoint.GridX, waypoint.GridY), WaypointObjectSize))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} waypoint out of reach from ({stop.X}, {stop.Y})");
            return;
        }
        bool Current()
        {
            if (!PlayerActionCurrent(player, action)) return false;
            if (use.TargetId == WaypointCatalog.ObjectId)
                return HideoutCatalog.ByArea(player.Layout.Hash) is null
                    || player.HideoutEditor.TryGet(use.TargetId, out _);
            lock (player.HideoutDoodads)
                return player.HideoutDoodads.TryGetValue(use.TargetId, out var skin)
                    && HideoutStationSkin(skin.Type) == "waypoint"
                    && (skin.X, skin.Y) == (waypoint.GridX, waypoint.GridY);
        }
        if (!Current()) return;
        await ActivateWaypoint(player, "clicked");
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.WorldPanelUi, use.TargetId),
            "0x007b open the World panel for waypoint travel", still: Current);
    }

    // Activates this area's waypoint for the character (saved, added to the saved ones) and tells the client: a new 0x4c with
    // the area's bit set plays the waypoint's activation. Towns activate on entry, other waypoints when the player comes near
    // or clicks them.
    public static async Task ActivateWaypoint(Player player, string why)
    {
        if (WaypointCatalog.Areas.Find(player.Layout.Hash) is not { } entry) return;
        if (HardcoreProgressBlocked(player)) return;
        lock (player.Character.Waypoints) if (!player.Character.Waypoints.Add(entry.Id)) return;
        player.RefreshBlockers();
        ClearLocalGateCheckpoint(player);
        CharacterSaves.AddWaypoints(CharacterName(player), [entry.Id]);
        await SendWaypointList(player, $"waypoint of {entry.Name} ({entry.Id}) activated: {why}");
    }

    /// <summary>Activates all valid waypoint area IDs in <paramref name="areaIds"/>, persists them once, and sends
    /// updated quest flags (0x02bc) + waypoints (0x004c). Returns the number of newly added waypoints.</summary>
    public static async Task<int> GrantWaypoints(Player player, IEnumerable<string> areaIds, string why = "waypoints granted")
    {
        if (HardcoreProgressBlocked(player)) return 0;
        var known = WaypointCatalog.Areas.Entries.Count > 0
            ? WaypointCatalog.Areas.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal)
            : null;
        List<string> added = [];
        lock (player.Character.Waypoints)
        {
            foreach (string raw in areaIds)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string id = raw.Trim();
                if (known is not null && !known.Contains(id)) continue;
                if (player.Character.Waypoints.Add(id)) added.Add(id);
            }
        }
        if (added.Count == 0) return 0;
        player.RefreshBlockers();
        CharacterSaves.AddWaypoints(CharacterName(player), added);
        if (WaypointCatalog.Areas.Entries.Count > 0 && !player.Closed && player.Connection.PlayerSent)
            await SendWaypointList(player, $"{why}: {added.Count} waypoint(s)");
        return added.Count;
    }

    // After the player is in: a town's (or Aspirants' Plaza's) waypoint activates on entry, then the character's waypoints (S→C 0x4c).
    public static async Task SendWaypoints(Player player)
    {
        if (WaypointCatalog.Areas.Entries.Count == 0) return;
        if (WaypointCatalog.Areas.Find(player.Layout.Hash) is { } wp
            && (wp.IsTown || wp.Id == WaypointCatalog.LabyrinthPlaza))
        {
            if (HardcoreProgressBlocked(player)) return;
            bool added;
            lock (player.Character.Waypoints) added = player.Character.Waypoints.Add(wp.Id);
            if (added) CharacterSaves.AddWaypoints(CharacterName(player), [wp.Id]);
        }
        await SendWaypointList(player, "the character's waypoints");
    }

    public static async Task SendWaypointList(Player player, string why)
    {
        var entries = WaypointCatalog.Areas.Entries;
        List<int> bits;
        lock (player.Character.Waypoints) bits = [.. Enumerable.Range(0, entries.Count)
            .Where(i => player.Character.Waypoints.Contains(entries[i].Id))];
        // The pins need their areas' access quest flags first (the player object carried the ones known at creation).
        if (player.Connection.PlayerSent)
        {
            await SendOwnWorldRecord(player, [], "0x02bc player quest flags (waypoints, current)", atGate: () => QuestFlagPresentation(player));
        }
        await Send(player, InstanceWaypoints.Waypoints(bits), $"0x004c waypoints: {bits.Count} activated ({why})");
    }

    // The player's quest flags as the client keeps them (QuestFlags rows, 16-waypoints.md §3): the flags the character's
    // quests set (12-quests.md §5; the client checks them too: Lioneye's Watch is accessible only with a1q1-KilledHillock),
    // and what the World panel needs (16-waypoints.md §4): the visit flags of every area entered or whose waypoint is
    // activated (they reveal the neighbouring pins and so the connection lines), and the access flags of the activated
    // waypoints' areas (their pins become travel targets).
    static (int LeagueFlag, string Flag)[]? _trialFlagsCache;
    static (int LeagueFlag, string Flag)[] CachedTrialFlags()
    {
        var cached = Volatile.Read(ref _trialFlagsCache);
        if (cached is not null) return cached;
        var built = LabyrinthTrials.Trials
            .Where(t => t.LeagueFlag > 0 && !string.IsNullOrEmpty(t.Flag))
            .Select(t => (t.LeagueFlag, t.Flag))
            .ToArray();
        if (built.Length > 0) Volatile.Write(ref _trialFlagsCache, built);
        return built;
    }

    public static List<int> PlayerQuestFlags(Player player)
    {
        // The quest flags as a snapshot, taken before the Waypoints lock (Player.QuestFlagsSnapshot): the two locks are
        // never held together.
        var own = player.Character.QuestFlagsSnapshot();
        BanditChoices.AddDialogueFlags(player, own);
        // Hideout session/UI flags are projected dynamically only once the account has a hideout (HaveHideout LQF 200).
        // Iterate a cached flat array under LeagueQuestFlags lock (zero boxing/resizing under the lock).
        var trialFlags = CachedTrialFlags();
        bool hasHideout, faustusUnlocked;
        ulong trialMask = 0;
        List<string>? extraTrialFlags = null;
        lock (player.Character.LeagueQuestFlags)
        {
            hasHideout = player.Character.LeagueQuestFlags.Contains(Quests.League.HaveHideout);
            faustusUnlocked = player.Character.LeagueQuestFlags.Contains(Quests.League.VillageFaustusMet);
            for (int i = 0; i < trialFlags.Length; i++)
                if (player.Character.LeagueQuestFlags.Contains(trialFlags[i].LeagueFlag))
                {
                    if (i < 64) trialMask |= 1UL << i;
                    else (extraTrialFlags ??= []).Add(trialFlags[i].Flag);
                }
        }
        if (trialMask != 0)
            for (int i = 0; i < trialFlags.Length && i < 64; i++)
                if ((trialMask & (1UL << i)) != 0)
                    own.Add(trialFlags[i].Flag);
        if (extraTrialFlags is not null)
            for (int i = 0; i < extraTrialFlags.Count; i++)
                own.Add(extraTrialFlags[i]);
        // Retail 3.29 permanently unlocks Scion at character creation and projects QF 531 (ScionUnlocked) onto every
        // character's Player +0x1b8 flags so Upper Sceptre cage / NPCTalk 705 stay coherent.
        own.Add("ScionUnlocked");
        // Read cached per-instance hideout projections only: PlayerQuestFlags runs inside the cipher gate (atGate) and combat lock.
        var proj = CachedHideoutProjection(player);
        bool inHideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        bool inOwnHideout = proj?.InOwnHideout ?? (inHideout && (player.InstanceOwner is null
            || Saves.SaveNames.Equals(player.InstanceOwner, CharacterName(player))));
        // What a module grants for this area alone (GameEvents.AreaQuestFlags): the client has it while it is here.
        var granted = GameEvents.RunAreaQuestFlags(player);
        // Delve_Main's embedded Hub sub-area (and the legacy Delve_Hub) is the player's own, like a hideout, via
        // the Delve module's ThisIsMyHideout area grant.
        bool delveHub = player.Layout.Hash == StashCatalog.DelveHub || granted?.Contains(Quests.ThisIsMyHideout) == true;
        if (hasHideout) own.Add(Quests.HideoutUnlocked);
        if (inOwnHideout)
        {
            own.Add(Quests.HideoutJukeboxEnabled);
            own.Add(Quests.CanEditHideout);
            own.Add(Quests.ThisIsMyHideout);
        }
        else if (delveHub)
            own.Add(Quests.ThisIsMyHideout);
        // Project CanSeeFaustusInHideout (QF 3509) in hideouts when the hideout owner's league unlocked Faustus.
        if (inHideout && (proj is { } p ? (p.SameOwnerLeague ? faustusUnlocked : p.OwnerHasFaustus) : inOwnHideout && faustusUnlocked))
            own.Add("CanSeeFaustusInHideout");
        // Project HaveThisHideout (QF 2037) in areas whose discoverable hideout is already unlocked on this account.
        if (proj?.HasClaimableHideout == true)
            own.Add("HaveThisHideout");
        if (!player.Character.Ssf && (inHideout || InTown(player)))
            own.Add("HideoutAsyncTradeEnabled");
        // The client requires IsMapOwner (QuestFlags row 2020) for map-owner HUD controls such as the Delirium and
        // Blight skip-delay (>>) buttons, regardless of which side encounters spawned in the map.
        if (MapDevices.IsMapArea(player.Layout.Hash)
            && (MapRunOf(player) is not { } run || string.IsNullOrEmpty(run.Owner)
                || Saves.SaveNames.Equals(run.Owner, CharacterName(player))))
            own.Add("IsMapOwner");
        if (granted is not null) own.UnionWith(granted);
        lock (player.Character.Waypoints)
            return [.. WaypointCatalog.Areas.Entries.Where(e => player.Character.Waypoints.Contains(e.Id)).SelectMany(e => e.AccessFlags ?? [])
                .Concat(player.Character.Visited.Concat(player.Character.Waypoints).SelectMany(id => WaypointCatalog.Visits.For(id)))
                .Concat(Quests.Rows(own.Where(f => inOwnHideout || delveHub || f != Quests.ThisIsMyHideout || granted?.Contains(f) == true)))
                .Distinct().Order()];
    }

    // Entering an area marks it visited (saved, added to the saved ones) after the player object is sent so the client's
    // 0x2bc quest-flag diff sees the area's StartQuestFlags (Visited-*) transition 0 -> 1 and plays its Enter* voice line.
    public static bool RecordVisit(Player player)
    {
        if (WaypointCatalog.Visits.For(player.Layout.Id).Count == 0) return false;
        if (HardcoreProgressBlocked(player)) return false;
        lock (player.Character.Waypoints) if (!player.Character.Visited.Add(player.Layout.Id)) return false;
        player.RefreshBlockers();
        CharacterSaves.AddVisited(CharacterName(player), [player.Layout.Id]);
        return true;
    }

    // C→S 0x4d: a waypoint picked on the World panel. An activated waypoint changes area (the player arrives next to its
    // waypoint); with Ctrl, the instance chooser first.
    public static async Task TravelByWaypoint(Player player, InstanceWaypoints.Travel travel)
    {
        var entry = WaypointCatalog.Areas.Find(travel.AreaHash16);
        bool activated;
        lock (player.Character.Waypoints) activated = entry is not null && player.Character.Waypoints.Contains(entry.Id);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004d waypoint travel to 0x{travel.AreaHash16:x4} ({entry?.Name ?? "no waypoint"}), " +
            $"u32 0x{travel.U32:x}{(travel.Ctrl ? ", Ctrl" : "")}{(activated ? "" : ": not activated, ignored")}");
        if (!activated) return;
        if (!CanTravel(player)) return;
        if (travel.Ctrl) await ShowInstances(player, travel.AreaHash16, atWaypoint: true);
        else await ChangeArea(player, new PendingTransfer(travel.AreaHash16, 0, false, AtWaypoint: true)
            { TransitionType = InstanceTransfer.TransitionWaypoint }, $"waypoint to {entry!.Name}");
    }

    /// <summary>Whether the player may start an area change from the World panel or a hideout warp: alive (the death
    /// screen owns the client while dead, and a pin clicked then would carry a dead player to another area) and not a
    /// recorded Hardcore death.</summary>
    static bool CanTravel(Player player) => player.PlayerLife > 0 && !player.Character.HardcoreDeathRecorded;

    /// <summary>Whether the instance chooser may list an area: a Labyrinth room (each room is its own instance and only
    /// <see cref="LabyrinthDay.Transfer"/> keeps the run and the day's node), a map area (the map device opens the map's
    /// instance; nothing else may join one) or a hideout (a visit goes through <see cref="WarpToPlayerHideout"/>, and
    /// another player's hideout instance must not be joinable).</summary>
    static bool ChooserAdmits(ushort area)
    {
        string? id = AreaTransitionCatalog.IdOf(area);
        if (id is null) return false;
        if (LabyrinthDay.DifficultyOf(id) is not null) return false;
        if (MapDevices.IsMapArea(area)) return false;
        return HideoutCatalog.ByArea(area) is null;
    }

    /// <summary>Whether the character has reached a town and activated at least one waypoint (required before warping
    /// to a hideout so brand-new Twilight Strand characters cannot bypass Hillock).</summary>
    static bool HasReachedTown(Player player)
    {
        if (player.Character.LastTown == 0) return false;
        lock (player.Character.Waypoints) return player.Character.Waypoints.Count > 0;
    }

    // Retail /hideout (C→S 0x16 cmd 45 or chat /hideout): works only from a town, hideout, or non-combat hub.
    // Refusals emit S→C 0x0018 BackendErrors 333 (0x014d, "You can't go to this area from here.").
    public static async Task HandleHideoutCommand(Player player, string argument)
    {
        if (!CanTravel(player)) return;
        if (IsNonCombatHub(player))
        {
            string target = argument?.Trim() ?? "";
            if (target.Length > 0) await WarpToPlayerHideout(player, target, "/hideout <name>");
            else await WarpToHideout(player, "/hideout");
            return;
        }
        await Send(player, InstanceProtocol.GameMessage(
                InstanceProtocol.GameMessageSource.BackendError,
                InstanceProtocol.BackendErrorId.CantChangeToHideoutFromHere),
            "0x0018 /hideout: refused outside a town or hideout (BackendErrors 333)");
    }

    // To the character's hideout (21-hideouts.md §3): "/hideout" (C→S 0x16 command 45) or the World panel's Hideout button
    // (C→S 0x17a). Its own instance (Auth re-enters the live one), arriving next to its waypoint.
    public static async Task WarpToHideout(Player player, string why, byte transitionType = InstanceTransfer.TransitionWaypoint, bool allowAutoCreate = true)
    {
        if (!CanTravel(player)) return;
        if (!HasReachedTown(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {why}: refused before reaching town");
            await Send(player, InstanceProtocol.GameMessage(
                    InstanceProtocol.GameMessageSource.BackendError,
                    InstanceProtocol.BackendErrorId.CantChangeToHideoutFromHere),
                $"0x0018 {why}: refused before reaching town (BackendErrors 333)");
            return;
        }
        if (!HasPersonalHideout(player) || HomeHideout(player) is not { } hideout)
        {
            if (allowAutoCreate && AccountUnlockedHideouts(player).Count > 0 && !HardcoreProgressBlocked(player))
            {
                await CreateHideoutForPlayer(player, null, why, transitionType);
                return;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} {why}: hideout not unlocked");
            if (player.Commands is not null)
                await player.Commands.Reply("To earn a personal Hideout, complete the quest \"Safe and Sound\" in Act 2.");
            return;
        }
        if (player.Layout.Hash == hideout.AreaHash16 && OwnHideout(player) && !IsGuildHideoutInstance(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {why}: already in the {hideout.Name}");
            return;
        }
        await ChangeArea(player, new PendingTransfer(hideout.AreaHash16, 0, false, AtWaypoint: true)
            { TransitionType = transitionType }, $"{why}: {hideout.Name}");
    }

    // The World panel opens only from the area's waypoint (Travel.UseWaypoint sends its object id with 0x7b kind 0);
    // the Hideout pin is accepted while that waypoint is still in reach, not from anywhere in the area.
    static bool AtWaypoint(Player player, uint waypointObject)
    {
        if (waypointObject != WaypointCatalog.ObjectId || player.Layout.Waypoint is not { } waypoint) return false;
        return PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (waypoint.GridX, waypoint.GridY), WaypointObjectSize);
    }

    // C→S 0x17a: visit a named character's hideout (self, same party, friend, or invited via 0x179).
    public static async Task WarpToPlayerHideout(Player player, string rawTarget, string why)
    {
        if (!CanTravel(player)) return;
        if (!HasReachedTown(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {why}: refused before reaching town");
            await Send(player, InstanceProtocol.GameMessage(
                    InstanceProtocol.GameMessageSource.BackendError,
                    InstanceProtocol.BackendErrorId.CantChangeToHideoutFromHere),
                $"0x0018 {why}: refused before reaching town (BackendErrors 333)");
            return;
        }
        string targetName = rawTarget.Trim();
        if (targetName.Length == 0)
        {
            await WarpToHideout(player, why);
            return;
        }
        targetName = OnlineName(targetName, orAccount: true);
        if (Saves.SaveNames.Equals(targetName, CharacterName(player))
            || player.Character.Account is not null && Saves.SaveNames.Equals(targetName, player.Character.Account))
        {
            await WarpToHideout(player, why);
            return;
        }
        var target = InGame.Keys.FirstOrDefault(c => c.Listed && !c.Closed && !c.LeavingArea
            && (Saves.SaveNames.Equals(CharacterName(c), targetName)
                || Saves.SaveNames.Equals(c.Character.Account, targetName)));
        if (target is null)
        {
            await (player.Commands?.Reply("Player not found.") ?? Task.CompletedTask);
            return;
        }
        if (ReferenceEquals(target, player)
            || Saves.SaveNames.Equals(CharacterName(target), CharacterName(player)))
        {
            await WarpToHideout(player, why);
            return;
        }
        bool sameLeague = !player.Character.Ssf && !target.Character.Ssf
            && player.Character.Hardcore == target.Character.Hardcore && player.Character.LeagueForm == target.Character.LeagueForm
            && string.Equals(player.Character.League, target.Character.League, StringComparison.OrdinalIgnoreCase);
        if (!sameLeague)
        {
            await (player.Commands?.Reply("You cannot visit that player's hideout.") ?? Task.CompletedTask);
            return;
        }
        if (!CanVisitHideout(player, target))
        {
            await (player.Commands?.Reply("You do not have permission to visit that player's hideout.") ?? Task.CompletedTask);
            return;
        }
        if (HomeHideout(target) is not { } hideout)
        {
            await (player.Commands?.Reply("That player does not have a hideout.") ?? Task.CompletedTask);
            return;
        }
        string ownerName = CharacterName(target);
        if (HideoutCatalog.ByArea(target.Layout.Hash) is not null && OwnHideout(target) && target.InstanceNumber != 0)
        {
            if (player.Layout.Hash == target.Layout.Hash && player.InstanceNumber == target.InstanceNumber) return;
            await ChangeArea(player,
                new PendingTransfer(target.Layout.Hash, target.InstanceNumber, false, AtWaypoint: true)
                { TransitionType = InstanceTransfer.TransitionWaypoint },
                $"{why}: {ownerName}'s {hideout.Name}");
            return;
        }
        if (player.Layout.Hash == hideout.AreaHash16 && Saves.SaveNames.Equals(player.InstanceOwner, ownerName))
            return;
        await ChangeArea(player,
            new PendingTransfer(hideout.AreaHash16, 0, false, AtWaypoint: true)
            { InstanceOwner = ownerName, TransitionType = InstanceTransfer.TransitionWaypoint },
            $"{why}: {ownerName}'s {hideout.Name}");
    }

    static bool CanVisitHideout(Player visitor, Player owner)
    {
        if (visitor.Character.Account is not null
            && Saves.SaveNames.Equals(visitor.Character.Account, owner.Character.Account))
            return true;
        return GameEvents.CanVisitHideout(visitor, owner);
    }

    /// <summary>Whether <paramref name="areaHash"/> is a safe returnable world area (a town, waypoint campaign area, or
    /// the player's own hideout) — excluding maps, pinnacle boss recipes, Labyrinth areas, Delve areas, and other players' hideouts.</summary>
    public static bool IsReturnableWorldArea(Player player, ushort areaHash)
    {
        if (areaHash == 0 || MapDevices.IsMapArea(areaHash)) return false;
        string? areaId = AreaTransitionCatalog.IdOf(areaHash);
        if (areaId is not null && (areaId.StartsWith("Delve", StringComparison.OrdinalIgnoreCase)
            || areaId == WaypointCatalog.LabyrinthPlaza
            || areaId.StartsWith("Labyrinth_", StringComparison.OrdinalIgnoreCase)
            || LabyrinthDay.DifficultyOf(areaId) is not null))
            return false;
        if (HideoutCatalog.ByArea(areaHash) is not null)
            return player.Layout.Hash == areaHash
                ? OwnHideout(player)
                : HomeHideout(player)?.AreaHash16 == areaHash;
        return WaypointCatalog.Areas.Find(areaHash) is not null;
    }

    /// <summary>Resolves a safe returnable world area and optional live instance from a recent or saved candidate,
    /// falling back to the player's home hideout, last town, or Lioneye's Watch (never returning an unreturnable area).</summary>
    public static (ushort Area, ulong Instance) ResolveReturnWorldArea(Player player,
        (ushort Area, ulong Instance)? recent, ushort? saved)
    {
        if (recent is { } r && IsReturnableWorldArea(player, r.Area)) return r;
        if (saved is ushort s && IsReturnableWorldArea(player, s)) return (s, 0);
        if (HomeHideout(player) is { AreaHash16: not 0 } home) return (home.AreaHash16, 0);
        ushort town = player.Character.LastTown;
        if (town != 0 && IsReturnableWorldArea(player, town)) return (town, 0);
        return (AreaLayouts.LioneyesWatch, 0);
    }

    public static HideoutCatalog.Hideout? HomeHideout(Player player)
    {
        string? area = SharedHideout(player)?.Area;
        if (string.IsNullOrWhiteSpace(area))
            area = CharacterSaves.Load(CharacterName(player))?.SelectedHideout;
        var hideout = HideoutCatalog.ByAreaId(area);
        // A hideout the player no longer owns (GameEvents.OwnedHideouts) gives way to the default, else the first owned one.
        if (hideout is null || !GameEvents.OwnedHideouts.Any) return hideout;
        var owned = GameEvents.HideoutsOwnedBy(player, AccountSelectableHideoutRows(player));
        if (owned.Contains((byte)hideout.Row)) return hideout;
        return HideoutCatalog.Default is { } d && owned.Contains((byte)d.Row) ? d
            : HideoutCatalog.Hideouts.FirstOrDefault(h => owned.Contains((byte)h.Row)) ?? HideoutCatalog.Default;
    }

    public static HideoutScene? HideoutFurniture(Player player) => player.Furniture ??=
        HideoutCatalog.ByArea(player.Layout.Hash) is { } hideout && HideoutCatalog.Default is { } fallback
            ? BuildHideoutFurniture(player, hideout, fallback) : null;

    static HideoutScene BuildHideoutFurniture(Player player, HideoutCatalog.Hideout hideout, HideoutCatalog.Hideout fallback)
    {
        var saved = SavedHideoutPlacements(player);
        var appearances = SavedHideoutAppearances(player);
        var variant = AccountMapDevice(player);
        var template = HideoutScene.Build(hideout, fallback, player.Layout.Walkable,
            variant is null && saved?.ContainsKey(MapDeviceKey) != true ? DeviceOffsets : null);
        var scene = HideoutEditing.Apply(template, saved);
        if (appearances?.GetValueOrDefault("bench") is { } benchApp)
        {
            byte v = HideoutCatalog.ClampVariation(scene.Bench.Hash, benchApp.Variation);
            string? bm = HideoutCatalog.ModelForVariation(scene.Bench.Hash, v) ?? scene.Bench.Model;
            scene = scene with
            {
                Bench = scene.Bench with
                {
                    Variation = v,
                    Model = bm,
                    CollisionRadius = HideoutCatalog.CollisionRadius(bm),
                    Mirrored = benchApp.Mirrored,
                }
            };
        }
        // An older save with an unsupported variant keeps the template's device at the saved position.
        if (variant is { } d && HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _) && ServableMapDevice(type))
        {
            byte v = HideoutCatalog.ClampVariation(d.Hash, d.Variation);
            string? model = HideoutCatalog.ModelForVariation(d.Hash, v);
            return scene with
            {
                Device = scene.Device with
                {
                    Name = "Map Device",
                    Hash = d.Hash,
                    Type = type,
                    Model = model,
                    Variation = v,
                    CollisionRadius = HideoutCatalog.CollisionRadius(model),
                    Mirrored = d.Mirrored,
                }
            };
        }
        if (appearances?.GetValueOrDefault(MapDeviceKey) is { } devApp)
        {
            byte v = HideoutCatalog.ClampVariation(scene.Device.Hash, devApp.Variation);
            string? dm = HideoutCatalog.ModelForVariation(scene.Device.Hash, v) ?? scene.Device.Model;
            return scene with
            {
                Device = scene.Device with
                {
                    Variation = v,
                    Model = dm,
                    CollisionRadius = HideoutCatalog.CollisionRadius(dm),
                    Mirrored = devApp.Mirrored,
                }
            };
        }
        return scene;
    }

    public static async Task SelectHideout(Player player, (int Row, bool Guild) selected)
    {
        if (player.PendingTransfer is not null || !CanTravel(player) || !HasReachedTown(player)) return;
        if (selected.Guild)
        {
            await GameEvents.RunGuildHideoutSelected(player, selected.Row);
            return;
        }
        var hideout = HideoutCatalog.Hideouts.FirstOrDefault(h => h.Row == selected.Row);
        if (hideout is null) return;
        if (!AccountCanSelectHideout(player, hideout)
            || (GameEvents.OwnedHideouts.Any && !GameEvents.HideoutsOwnedBy(player, AccountSelectableHideoutRows(player)).Contains((byte)hideout.Row)))
        {
            Console.WriteLine($"[gateway] {CharacterName(player)} select hideout row {hideout.Row} ({hideout.AreaId}) refused: not unlocked or owned");
            if (player.Commands is not null)
                await player.Commands.Reply("You have not unlocked that Hideout.");
            return;
        }
        SelectAccountHideout(player, hideout.AreaId);
        bool hasHideoutFlags;
        lock (player.Character.LeagueQuestFlags)
            hasHideoutFlags = player.Character.LeagueQuestFlags.Contains(Quests.League.HaveHideout)
                && player.Character.LeagueQuestFlags.Contains(Quests.League.UnlockedHideouts);
        if (!hasHideoutFlags)
            await SetLeagueQuestFlags(player, [Quests.League.UnlockedHideouts, Quests.League.HaveHideout]);
        EndNpcTalk(player);
        await Send(player, InstanceNpcs.Talk(0), "0x0084 close hideout dialogue");
        await SendWorldRecord(player, player.Id, InstanceEntities.PlayerHideoutsUpdate(player.Id, hideout.Hash16, GameEvents.ResolveGuildHideoutHash(player) ?? 0),
            $"0x02bc selected personal hideout: {hideout.Name}");
        Console.WriteLine($"[gateway] {CharacterName(player)} selected hideout row {hideout.Row}: {hideout.AreaId}");
        await WarpToHideout(player, "Helena: Select Hideout");
    }

    // 0x2b4 now; the move itself (0x27) once the client acknowledges with 0x2cd.
    public static Task ChangeArea(Player player, PendingTransfer t, string why) =>
        ChangeArea(player, t, why, allowWhileDead: false);

    public static async Task ChangeArea(Player player, PendingTransfer t, string why, bool allowWhileDead)
    {
        if (player.PlayerLife == 0 && !allowWhileDead)
        {
            t.Done?.Invoke(new() { Ok = false, Error = "cannot change area while dead" });
            return;
        }
        if (LeceHandshake.Refusal(player, t.Area) is { } modArea)
        {
            t.Done?.Invoke(new() { Ok = false, Error = modArea });
            await PlayerOf(player).Tell(modArea);
            return;
        }
        foreach (var check in GameEvents.TravelRefusal.For(player))
            if (check(player, t) is { } refusal)
            {
                t.Done?.Invoke(new() { Ok = false, Error = refusal });
                await player.Commands!.Reply(refusal);
                return;
            }
        if (!await Program.BeginAreaDeparture(player, t))
        {
            t.Done?.Invoke(new() { Ok = false, Error = "area change refused" });
            return;
        }
        if (player.Closed || player.Character.HardcoreDeathRecorded || !ReferenceEquals(player.PendingTransfer, t)) return;
        await Send(player, InstanceTransfer.ChangeArea(t.Area, t.LoadingScreen), $"0x02b4 change area to 0x{t.Area:x4} ({why})",
            still: () => !player.Closed && !player.Character.HardcoreDeathRecorded && ReferenceEquals(player.PendingTransfer, t));
        // If the client never acknowledges, move it anyway after a moment.
        _ = AreaFrames.Start(async () => { await AreaDelayCore(player, 2, default, playerOwned: true); if (ReferenceEquals(player.PendingTransfer, t)) await RunTransfer(player, t); });
    }

    static async Task RunTransfer(Player player, PendingTransfer t)
    {
        try { await Transfer(player, t).ConfigureAwait(false); }
        catch (Exception ex) when (player.Closed && ex is IOException or ObjectDisposedException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} transfer error: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
        }
    }

    static readonly RuleTable<Player, Lock> TransferClaimLocks = new();

    /// <summary>Cancels an in-flight area change from outside the transfer flow — a Hardcore death while the move is in
    /// flight. Nulling the ticket alone left <see cref="Player.LeavingArea"/> set, so every LeavingArea-gated path (the
    /// death screen, Resurrect) did nothing and the player stayed out of the instance's presence. If <see cref="Transfer"/>
    /// already claimed the ticket (or already accepted the move), <see cref="Transfer"/> owns the single cancellation.</summary>
    public static async Task CancelAreaChange(Player player)
    {
        PendingTransfer? t;
        lock (TransferClaimLocks.GetOrCreateValue(player))
        {
            if (player.TransferAccepted) return;
            t = player.PendingTransfer;
            player.PendingTransfer = null;
        }
        if (t is null) return;
        await Program.AfterAreaDeparture(player, () => CancelClaimedTransfer(player, t));
    }

    static async Task CancelClaimedTransfer(Player player, PendingTransfer t)
    {
        try
        {
            await RunOnAreaFrame(player, async () =>
            {
                var failure = new ControlResponse { Ok = false, Error = "cancelled" };
                t.Done?.Invoke(failure);
                if (!player.Closed && !Volatile.Read(ref player.PendingCharacterSelectExit))
                {
                    ResumeVitalsAfterFailedTransfer(player);
                    player.ResumeAfterFailedTransfer();
                    await SendCancelChangeArea(player);
                    await GameEvents.RunTransferFailed(player);
                }
                foreach (var resolved in GameEvents.TransferResolved.For(player)) await resolved(player, t, failure);
            });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} cancel change area: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
        }
    }

    static async Task SendCancelChangeArea(Player player)
    {
        if (player.Closed || !player.Connection.Connected) return;
        try { await Send(player, InstanceTransfer.CancelChangeArea(), "0x02b5 cancel change area"); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    static Task RunOnAreaFrame(Player player, Func<Task> work) =>
        player.Area.Owned ? work() : player.Frames.Run(work);

    // The capture tour's next step (CaptureTour), after an area load (0x7d) or when /tour starts: at the tour's current
    // stop, wait for scripts/walkmaps to write it, then go to a new instance of the next (area, seed). A tour saved before
    // a restart (data/tour-left.txt) resumes at the character's first area load.
    public static async Task ContinueTour(Player player, bool starting = false)
    {
        // Tours record with scripts/walkmaps: without it a saved tour (data/tour-left.txt) is left alone.
        if (!CurrentGameWork || !AreaLayouts.Recording) return;
        string character = CharacterName(player);
        if (!starting && CaptureTour.Resume(character) is { } resumed)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {resumed}");
            await player.Commands!.Reply(resumed);
            if (!CurrentGameWork) return;
            starting = true;
        }
        if (!CaptureTour.Active(character)) return;
        if (!starting && CaptureTour.IsCurrent(character, player.Layout.Id, player.Seed))
        {
            CaptureTour.MarkArrived(character);
            bool ok = await CaptureTour.WaitForCapture(character, player.Layout.Id, player.Seed);
            if (!CurrentGameWork) return;
            Console.WriteLine($"[gateway] {player.Connection.Remote} tour: {player.Layout.Id} seed {player.Seed} {(ok ? "captured" : "NOT captured (120 s; is live.ps1 -Walkmaps running?)")}");
            TourRecords.Write(player.Layout.Id, player.Seed, ok ? "captured" : "not captured", layout: player.Layout);
        }
        // An area the tour did not send the player to, unless the tour waits for the client to come back.
        else if (!starting && !CaptureTour.Waiting(character)) return;
        string done = CaptureTour.Summary(character);
        if (CaptureTour.Next(character) is not var (area, hash, seed))
        {
            await player.Commands!.Reply($"Tour finished: {done}.");
            if (!CurrentGameWork) return;
            return;
        }
        await ChangeArea(player, new PendingTransfer(hash, 0, true, AtSpawn: true) { Seed = seed }, $"tour: {area} seed {seed}");
        if (!CurrentGameWork) return;
        // A seed the client itself cannot generate ("Terrain generation failed" in Client/logs/Client.txt): the client
        // shows the exception and hangs. The stop goes to tour-failures.txt and the tour waits: nothing more is sent to
        // that client; after a restart (live.ps1) the next area load goes on.
        for (var until = DateTime.UtcNow.AddMinutes(10); DateTime.UtcNow < until && CaptureTour.IsCurrent(character, area, seed); await AreaWait(PlayerUpdateRole.Tour, 2000))
            if (CaptureTour.Failed(character, area, seed) is { } failure)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} tour: {area} seed {seed} failed in the client ({failure}); waiting: restart the client with live.ps1 and log in, the tour goes on");
                return;
            }
    }
    // Auth moves the player and issues the destination ticket; the Gateway pre-generates the destination area while the
    // client displays "Entering <area>" (0x2b4), then 0x27 hides the banner, opens the loading screen and connects there.
    public static async Task Transfer(Player player,
        PendingTransfer t, Func<ControlRequest, Task<ControlResponse>>? control = null)
    {
        lock (TransferClaimLocks.GetOrCreateValue(player))
        {
            if (!ReferenceEquals(player.PendingTransfer, t)) return; // the acknowledgement, fallback timer, and CancelAreaChange can race
            player.PendingTransfer = null;
        }
        await Program.AfterAreaDeparture(player, () => CompleteTransfer(player, t, control));
    }

    static async Task CompleteTransfer(Player player, PendingTransfer t, Func<ControlRequest, Task<ControlResponse>>? control)
    {
        string remote = player.Connection.Remote;
        var call = control ?? (request => InstanceControl.CallAsync(request));

        // The move did not happen, so the character is still playing on this connection: "release" the destination ticket
        // (Auth puts the character back into the instance it is in and keeps its login session) instead of "leave", which
        // for the newest ticket ends the session and refuses every later area change.
        async Task TryLeaveTicket(uint ticket)
        {
            try
            {
                await call(new ControlRequest { Op = "release", Ticket = ticket, Instance = player.InstanceNumber, Area = player.Layout.Hash })
                    .ConfigureAwait(false);
            }
            catch (Exception ex) { Console.WriteLine($"[gateway] {remote} transfer cleanup release failed for ticket 0x{ticket:x8}: {ex.Message}"); }
        }

        Task FailOnFrame(ControlResponse failure, bool restoreSession, bool resumeVitals) =>
            RunOnAreaFrame(player, async () =>
            {
                t.Done?.Invoke(failure);
                if (restoreSession && !player.Closed && !Volatile.Read(ref player.PendingCharacterSelectExit))
                {
                    if (resumeVitals) ResumeVitalsAfterFailedTransfer(player);
                    player.ResumeAfterFailedTransfer();
                    await SendCancelChangeArea(player);
                    if (failure.Error == ControlResponse.SinglePlayerInstanceFull)
                        await player.Commands!.Reply(ControlResponse.SinglePlayerInstanceFull);
                    await GameEvents.RunTransferFailed(player);
                }
                foreach (var resolved in GameEvents.TransferResolved.For(player)) await resolved(player, t, failure);
            });

        bool exiting = Volatile.Read(ref player.PendingCharacterSelectExit);
        bool closed = player.Closed;
        if (closed || exiting || player.Character.HardcoreDeathRecorded)
        {
            bool hcDead = player.Character.HardcoreDeathRecorded && !closed && !exiting;
            var fail = new ControlResponse { Ok = false, Error = closed ? "connection closed" : exiting ? "exiting to character select" : "hardcore death" };
            await FailOnFrame(fail, restoreSession: hcDead, resumeVitals: false).ConfigureAwait(false);
            return;
        }
        if (!RetireVitalsForTransfer(player))
        {
            var fail = new ControlResponse { Ok = false, Error = "connection replaced" };
            Console.WriteLine($"[gateway] {remote} transfer refused: saved life and mana belong to a newer connection");
            await FailOnFrame(fail, restoreSession: true, resumeVitals: false).ConfigureAwait(false);
            return;
        }
        ulong join = t.Instance != 0 || t.New || !string.IsNullOrWhiteSpace(t.InstanceOwner) ? 0
            : InstanceEvents.TransferInstance.For(player).Select(run => run(player, t)).FirstOrDefault(i => i != 0);
        uint sourceTicket = player.Ticket;
        string? soloOwner = player.Character.Ssf ? player.Character.Id?.ToString("N") : null;
        string characterName = CharacterName(player);
        string? league = player.Character.League;
        string? leagueForm = player.Character.LeagueForm;
        byte allocationMode = player.PartyAllocationMode;
        bool foreignOwner = !string.IsNullOrWhiteSpace(t.InstanceOwner)
            && !Saves.SaveNames.Equals(t.InstanceOwner, characterName);
        // A copy of an instance (InstanceCopy) is a new instance at the source's seed, with the source's composed area.
        var copy = t.New && t.Instance == 0 ? t.CopyOf : null;
        // A new instance that keeps the one the player leaves open (PendingTransfer.HoldsPrevious).
        bool holds = t.New && t.Instance == 0 && !foreignOwner && t.HoldsPrevious;
        uint seed = copy is { Seed: not 0 } && t.Seed == 0 ? copy.Seed : t.Seed;
        if (copy is not null && (copy.Source.KeptAreaStats is null || seed == 0 || foreignOwner))
        {
            string reason = foreignOwner ? "cannot copy into another character's instance" : "nothing to copy";
            var fail = new ControlResponse { Ok = false, Error = reason };
            Console.WriteLine($"[gateway] {remote} transfer refused: {(foreignOwner ? reason : "the instance to copy has no composed area or seed")}");
            await FailOnFrame(fail, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            return;
        }
        var transferMap = t.Map ?? copy?.Source.Map;

        // Run Auth's transfer request off the area frame so other players keep stepping and a disconnect that stops
        // AreaFrames.Drive() still releases any newly issued ticket.
        ControlResponse r;
        var request = new ControlRequest
        {
            Op = "transfer", Ticket = sourceTicket, Area = t.Area, Instance = t.Instance, New = t.New, Seed = seed,
            Owner = t.InstanceOwner, HoldsSource = holds, SinglePlayer = transferMap?.Mods.Get(Stat.MapSoloMode) > 0,
        };
        try
        {
            r = await call(join != 0 ? request with { Instance = join } : request).ConfigureAwait(false);
            // A vanished or inaccessible party instance falls back to the default destination. A full Valdo map refuses entry.
            if (join != 0 && !r.Ok && r.Error != ControlResponse.SinglePlayerInstanceFull)
                r = await call(request).ConfigureAwait(false);
            else if (join != 0 && r.Ok) Console.WriteLine($"[gateway] {remote} transfer: joins party instance {join}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] {remote} transfer control call failed: {ex.Message}");
            var fail = new ControlResponse { Ok = false, Error = ex.Message };
            await FailOnFrame(fail, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            throw;
        }
        if (!r.Ok)
        {
            Console.WriteLine($"[gateway] {remote} transfer failed: {r.Error}");
            await FailOnFrame(r, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            return;
        }
        exiting = Volatile.Read(ref player.PendingCharacterSelectExit);
        closed = player.Closed;
        if (closed || exiting || player.Character.HardcoreDeathRecorded)
        {
            bool hcDead = player.Character.HardcoreDeathRecorded && !closed && !exiting;
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
            var fail = new ControlResponse { Ok = false, Error = closed ? "connection closed" : exiting ? "exiting to character select" : "hardcore death" };
            await FailOnFrame(fail, restoreSession: hcDead, resumeVitals: hcDead).ConfigureAwait(false);
            return;
        }
        // A copy fills the new instance before anyone can be sent to it: a new instance of the same area at the source's
        // seed, which has not composed its own area yet.
        bool copyMismatch = copy is not null && (r.Area != t.Area || r.Seed != seed || r.IsTown);
        bool copyFailed = copyMismatch;
        try
        {
            // The new instance holds the one the player leaves only when Auth holds it too (Auth keeps both alike); a copy
            // that will be refused creates no holder here.
            InstanceState? destination = holds && r.Holds != 0 && r.Holds == player.InstanceNumber && !r.IsTown && !copyMismatch
                ? Program.Instances.Prepare(r.Instance, r.Created, soloOwner, holds: player.Instance) : null;
            if (holds && r.Holds != 0 && !copyMismatch && destination?.Holds is null)
                Console.WriteLine($"[gateway] {remote} transfer: instance {r.Instance} does not hold {player.InstanceNumber} (Auth holds {r.Holds})");
            if (copy is not null && !copyMismatch)
                copyFailed = !Program.Instances.Prepare(r.Instance, r.Created, soloOwner).CopyAreaFrom(copy.Source, copy.ExtraStats);
        }
        catch (Exception ex)
        {
            Program.Instances.ClearPreparedLayoutIfEmpty(r.Instance, r.Created, soloOwner);
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
            var fail = new ControlResponse { Ok = false, Error = ex.Message };
            await FailOnFrame(fail, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            throw;
        }
        if (copyFailed)
        {
            Console.WriteLine($"[gateway] {remote} transfer failed: instance {r.Instance} (area 0x{r.Area:x4}, seed {r.Seed}) cannot be a copy");
            Program.Instances.ClearPreparedLayoutIfEmpty(r.Instance, r.Created, soloOwner);
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
            var fail = new ControlResponse { Ok = false, Error = "instance copy failed" };
            await FailOnFrame(fail, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            return;
        }
        // Publish the destination instance immediately so following party members join the same instance while
        // pre-generation runs, and record only TicketArrivals (not t.Done) before PrepareTransferArea. A copy without its
        // own map run keeps the source's (its level is part of the layout).
        player.TransferredTo = (r.Area, r.Instance);
        if (transferMap is not null) MapDevice.TicketArrivals[r.Ticket] = transferMap;
        // Generate the destination seed and layout before 0x27 opens the client's loading screen, so the new connection
        // can send 0x11 and 0x1d immediately when the client connects.
        Program.PreparedArea prepared;
        try
        {
            prepared = await Task.Run(async () =>
            {
                await ServerModules.WaitForReloadAsync().ConfigureAwait(false);
                    if (!r.IsTown && !copyMismatch)
                        Program.Instances.Prepare(r.Instance, r.Created, soloOwner).CapturePartyAllocationMode(allocationMode);
                return PrepareTransferArea(r.Instance, r.Created, soloOwner, r.Ticket, r.Area, r.Seed,
                    characterName, league, leagueForm);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            player.TransferredTo = null;
            MapDevice.TicketArrivals.TryRemove(r.Ticket, out _);
            Program.Instances.ClearPreparedLayoutIfEmpty(r.Instance, r.Created, soloOwner);
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
            var fail = new ControlResponse { Ok = false, Error = ex.Message };
            await FailOnFrame(fail, restoreSession: true, resumeVitals: true).ConfigureAwait(false);
            throw;
        }
        exiting = Volatile.Read(ref player.PendingCharacterSelectExit);
        closed = player.Closed;
        if (closed || exiting || player.Character.HardcoreDeathRecorded)
        {
            bool hcDead = player.Character.HardcoreDeathRecorded && !closed && !exiting;
            player.TransferredTo = null;
            MapDevice.TicketArrivals.TryRemove(r.Ticket, out _);
            Program.Instances.ClearPreparedLayoutIfEmpty(r.Instance, r.Created, soloOwner);
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
            var fail = new ControlResponse { Ok = false, Error = closed ? "connection closed" : exiting ? "exiting to character select" : "hardcore death" };
            await FailOnFrame(fail, restoreSession: hcDead, resumeVitals: hcDead).ConfigureAwait(false);
            return;
        }
        bool abandoned = false;
        await RunOnAreaFrame(player, async () =>
        {
            bool frameExiting = Volatile.Read(ref player.PendingCharacterSelectExit);
            bool frameClosed = player.Closed;
            if (frameClosed || frameExiting || player.Character.HardcoreDeathRecorded)
            {
                abandoned = true;
                player.TransferredTo = null;
                bool hcDead = player.Character.HardcoreDeathRecorded && !frameClosed && !frameExiting;
                var fail = new ControlResponse { Ok = false, Error = frameClosed ? "connection closed" : frameExiting ? "exiting to character select" : "hardcore death" };
                t.Done?.Invoke(fail);
                if (hcDead)
                {
                    ResumeVitalsAfterFailedTransfer(player);
                    player.ResumeAfterFailedTransfer();
                    await SendCancelChangeArea(player);
                    await GameEvents.RunTransferFailed(player);
                }
                foreach (var resolved in GameEvents.TransferResolved.For(player)) await resolved(player, t, fail);
                return;
            }
            player.TransferAccepted = true;
            ClearSessionQuestFlags(player, r.Area, r.Instance);
            player.TransferredTo = (r.Area, r.Instance);
            t.Done?.Invoke(r);
            foreach (var resolved in GameEvents.TransferResolved.For(player)) await resolved(player, t, r);
            CarryCharges(player, r.Ticket);
            CarryFortification(player, r.Ticket);
            CarryRampage(player, r.Ticket);
            CarryResourceEffects(player, r.Ticket);
            CarryWardBreak(player, r.Ticket);
            CarryCooldownTriggers(player, r.Ticket);
            CarryRage(player, r.Ticket);
            CarryVaalSouls(player, r.Ticket);
            CarryTemporarySummons(player, r.Ticket);
            player.Retire();
            FlushAreaProgress(player);
            LeechOf(player).Clear(AreaTime(player));
            player.InvalidateIncomingHits(); // Recent enemy contacts never cross an area connection.
            if (t.AtWaypoint) WaypointArrivals[r.Ticket] = 0;
            else if (t.ArriveAt is { } spot) SpotArrivals[r.Ticket] = spot;
            else if (t.ArrivalKind != 0) RecordArrivalKind(r.Ticket, t.ArrivalKind);
            else if (!t.AtSpawn)
            {
                AreaLayouts.CameFrom[r.Ticket] = KitavaActTen.ArrivalSource(player.Layout.Id, t.Area) ?? player.Layout.Hash;
                if (t.ArrivalEntrance is int entrance) AreaLayouts.ArrivalEntrances[r.Ticket] = entrance;
            }
            RecordTransferTicket(r.Ticket);
            string host = GatewayEndpoint.Host;
            ushort port = GatewayEndpoint.Port;
            await Send(player, InstanceTransfer.ConnectInstance(host, port, r.Ticket, r.Area, player.Connection.TicketKey(r.Ticket), data8: player.Connection.TicketData8(r.Ticket),
                transitionType: t.TransitionType),
                $"0x0027 connect to instance {r.Instance} of area 0x{r.Area:x4} (seed {prepared.Seed}) at {host}:{port}, ticket 0x{r.Ticket:x8}");
        }).ConfigureAwait(false);
        if (abandoned)
        {
            MapDevice.TicketArrivals.TryRemove(r.Ticket, out _);
            ArrivalKinds.TryRemove(r.Ticket, out _);
            TransferTickets.TryRemove(r.Ticket, out _);
            Program.Instances.ClearPreparedLayoutIfEmpty(r.Instance, r.Created, soloOwner);
            await TryLeaveTicket(r.Ticket).ConfigureAwait(false);
        }
    }

    // A session quest flag (SessionQuestFlags.dat) lasts only while the player stays in the same instance: drop it from
    // the connection once Auth has accepted the move, before the client is sent to the new instance. Only here: Transfer
    // is the move's single commit point, and a failed transfer returns before this point, so a player who stays keeps
    // the flag. A reload into the exact same area and instance (the ascendancy / descendancy reloads, which re-enter the
    // instance they are in) is not a move and keeps it too; entering a new instance of the same area (e.g. Ctrl-click
    // instance reset or another map on the same tileset) or another area clears it. Only IsSession flags go, never the
    // login-granted ones (Quests.EveryCharacter: five of them are session rows too), never UnearnedQuestFlags, never
    // LeagueQuestFlags, and nothing is written to the save (the save never holds a session flag:
    // CharacterSaves.ChangeQuestFlags filters them). CommitQuestFlags must not do this: its monster-kill callers run
    // mid-combat. This runs on the area frame, where QuestFlags is changed.
    internal static void ClearSessionQuestFlags(Player player, ushort destinationArea, ulong destinationInstance)
    {
        if (destinationArea == player.Layout.Hash && destinationInstance == player.InstanceNumber) return;
        List<string> cleared;
        lock (player.Character.QuestFlagsLock)
        {
            cleared = [.. player.Character.QuestFlags.Where(f => QuestStates.Default.IsSession(f) && !Quests.EveryCharacter.Contains(f))];
            foreach (string flag in cleared) player.Character.QuestFlags.Remove(flag);
        }
        if (cleared.Count > 0)
        {
            player.RefreshBlockers();
            Console.WriteLine($"[gateway] {CharacterName(player)}: session quest flag(s) cleared on instance change: {string.Join(", ", cleared)}");
        }
    }
}
