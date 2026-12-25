using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using static Program;

public static partial class Game
{
    /// <summary>A buried Pandemonium Sentinel. The area shares the cache and drone. Only the map owner gets the deployment button.</summary>
    internal sealed class MapSentinels(byte row, int league, QuestObjectTypes.Info cache, MonsterCatalog.Variety drone,
        int tagLimit, int duration, ushort tagVisual)
    {
        const string SaveKey = "Sentinel/encounter";
        const uint Salt = 0x53454e54;
        enum Phase { Buried, Ready, Deployed, Spent }

        sealed class Encounter
        {
            public readonly SemaphoreSlim Gate = new(1, 1);
            public int X { get; init; }
            public int Y { get; init; }
            public uint CacheId { get; set; }
            public Phase Phase { get; set; }
            public uint DroneId { get; set; }
            public int DroneX { get; set; }
            public int DroneY { get; set; }
            public int Tags { get; set; }
            public double Until { get; set; }
            public double NextPulse { get; set; }

            public void Save(Player player) => player.Instance.ContentState[SaveKey] = JsonSerializer.Serialize(this);
        }

        readonly Store<InstanceState, Encounter> encounters = new();
        static readonly IReadOnlyDictionary<uint, int> Tagged = new Dictionary<uint, int> { [Stat.TaggedBySentinel] = 1 };

        internal static void Register(string owner)
        {
            if (ClientTables.TableOrNull("Rulesets")?.First("Id", "SentinelRandomEncounterRules") is not { Index: <= byte.MaxValue } rules
                || ClientTables.TableOrNull("CoreLeagues")?.First("Id", "Sentinel") is not { } league
                || ClientTables.TableOrNull("DroneTypes")?.First("Id", "Drone2") is not { } type
                || type.IntOrNull("__col2") is not int variety
                || Monsters.Find(variety) is not { Supported: true, StateMachine: { } sm, StateMachineComponentIndex: >= 0 } drone
                || sm.IndexOf("tags_remaining") < 0 || sm.IndexOf("drone_total_lifetime") < 0 || sm.IndexOfTimer("drone_lifetime") < 0
                || QuestObjectTypes.Find("Metadata/MiscellaneousObjects/Sentinel/SentinelRandomEncounterObject") is not { } cache
                || !QuestObject.CanSerialize(cache.Components, true)) return;

            // The highest non-crafted Pandemonium base supplies the map drone's tag budget and lifetime.
            var basis = ClientTables.TableOrEmpty("DroneBaseTypes")
                .Where(b => b.IntOrNull("Type") == type.Index && !b.Bool("CreatedViaPowerCore"))
                .OrderByDescending(b => b.Int("EnemyLimit")).FirstOrDefault();
            if (basis.Table is null || basis.Int("EnemyLimit") <= 0 || basis.Int("Duration") <= 0) return;
            var maps = new MapSentinels((byte)rules.Index, league.Index, cache, drone,
                basis.Int("EnemyLimit"), basis.Int("Duration"), BuffRows.Find("sentinel_tag_visual_blue"));
            GameEvents.AreaRuleset.Add(owner, maps.Header);
            GameEvents.AreaGenerated.Add(owner, maps.Generate);
            GameEvents.PlayerEntered.Add(owner, maps.Enter);
            GameEvents.ObjectUse.Add(owner, maps.Collect);
            GameEvents.RulesetAction((byte)rules.Index).Add(owner, maps.Deploy);
            GameEvents.AreaTick.Add(owner, player => maps.Find(player) is { } encounter
                ? (p, _) => maps.Tick(p, encounter) : null);
        }

        Encounter? Find(Player player)
        {
            if (player.Instance is not { } instance) return null;
            if (encounters.TryGetValue(instance, out var existing)) return existing;
            return instance.ContentState.TryGetValue(SaveKey, out string? saved)
                ? encounters.GetValue(instance, _ => JsonSerializer.Deserialize<Encounter>(saved)!) : null;
        }

        (byte Row, byte? PreloadGroup)? Header(Player player)
        {
            if (MapRunOf(player) is not { Owner.Length: > 0 } run) return null;
            if (Find(player) is not null) return (row, null);
            if (!AllowsRandomLeagueEncounters(player) || player.Layout.Walkable is null) return null;
            var area = AreaInfo.Load(GamePack.Default.TryRead, run.Area.Id, run.Area.Level) with
            {
                Stats = (player.Instance.KeptAreaStats ?? run.Mods.Stats).ToDictionary(s => (int)s.Key, s => s.Value),
                HardMode = LeagueFor(player).HardMode,
            };
            uint seed = player.Seed ^ Salt;
            if (ExtraTerrainFeatures.LeagueCount(area, new LevelRandom(seed, false), league) == 0
                || MapStrongboxes.Positions(player.Layout, seed, 1, preferAmbushPoints: false) is not [var cell]
                || !AllowsRandomLeagueEncounters(player, cell)) return null;
            encounters.GetValue(player.Instance, _ => new() { X = cell.X, Y = cell.Y }).Save(player);
            return (row, null);
        }

        static bool Owner(Player player) => MapRunOf(player)?.Owner is { Length: > 0 } name
            && name.Equals(CharacterName(player), StringComparison.OrdinalIgnoreCase);

        static bool CanAct(Player player) => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
            && player.PlayerLife > 0 && Owner(player);

        Task Hud(Player player, byte[] payload) => Send(player, InstanceRulesets.Data(row, payload), $"Sentinel HUD {payload[0]}");
        Task Bind(Player player, uint id) => Hud(player, new BlobWriter().U8(1).U32(id).ToArray());

        static StateMachineData CacheStates(bool collected)
        {
            var initial = new StateMachineData([0], 0, ["interacted"]);
            // An update that omits the override flag lets the client keep its own default shared state. The cache's
            // "interacted" state is driven by the server's interaction result, so the repaired update must set it.
            return collected ? initial.Set("interacted", 1) : initial;
        }
        static RewardDisplayData Display(bool collected) => new(null, OpenAttempts: collected ? 1 : 0);

        async Task Generate(Player player)
        {
            if (Find(player) is not { } encounter) return;
            // A regenerated world has no live drone. A deployment still consumes the one use.
            if (encounter.Phase == Phase.Deployed && !player.Area.Objects.Has(encounter.DroneId))
            {
                encounter.Phase = Phase.Spent;
                encounter.DroneId = 0;
            }
            if (encounter.CacheId != 0 && player.Area.Objects.Has(encounter.CacheId)) return;
            bool collected = encounter.Phase != Phase.Buried;
            var obj = new QuestObject(encounter.X, encounter.Y, cache.Components)
            {
                Awake = true, InteractionFlags = (byte)(collected ? 0 : 1), HideMinimapIcon = collected,
                StateMachine = CacheStates(collected), RewardDisplay = Display(collected),
            };
            uint id = player.TakeObjectId();
            if (await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(cache.Type), obj.Blob()),
                $"Sentinel cache 0x{id:x} at ({encounter.X}, {encounter.Y})")) encounter.CacheId = id;
            encounter.Save(player);
        }

        async Task Enter(Player player)
        {
            if (Find(player) is not { } encounter) return;
            await encounter.Gate.WaitAsync();
            try
            {
                double now = AreaTime(player);
                if (encounter.Phase == Phase.Deployed && now >= encounter.Until)
                    await Expire(player, encounter);
                if (!Owner(player) || encounter.Phase is Phase.Buried or Phase.Spent)
                    await Hud(player, [0, 0, 0]);
                else if (encounter.Phase == Phase.Ready)
                    await Hud(player, [0, 1, 0]);
                else
                {
                    await Hud(player, [0, 1, 1]);
                    await Bind(player, encounter.DroneId);
                }
                if (encounter.Phase == Phase.Deployed) await UpdateDrone(player, encounter, now);
            }
            finally { encounter.Gate.Release(); }
        }

        async Task<bool> Collect(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
        {
            if (use.TargetId == 0 || Find(player) is not { } encounter || encounter.CacheId != use.TargetId) return false;
            if (!CanAct(player) || encounter.Phase != Phase.Buried)
            {
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
                return true;
            }
            if (!TryBeginObjectWalk(player, requestedAt, encounter.X, encounter.Y, cache.Size, out var walk)) return true;
            var (action, now, here, _, arrive) = walk;
            using var interaction = new ObjectInteraction(player, use.TargetId, action);
            if (!use.Started)
                await SendWorldRecord(player, player.Id,
                    InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, encounter.X, encounter.Y,
                        use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                    null, still: () => PlayerActionCurrent(player, action));
            if (arrive > now) await AreaDelay(player, arrive - now);
            await encounter.Gate.WaitAsync();
            try
            {
                if (!PlayerActionCurrent(player, action) || !CanAct(player) || encounter.Phase != Phase.Buried
                    || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (encounter.X, encounter.Y), cache.Size)) return true;
                encounter.Phase = Phase.Ready;
                encounter.Save(player);
                await Hud(player, [0, 1, 0]);
                uint id = encounter.CacheId;
                await SendWorldRecords(player, id, () =>
                [
                    InstanceEntities.StateMachineUpdate(id, 2, CacheStates(true)),
                    InstanceEntities.ComponentUpdate(id, 3, [0]),
                    InstanceEntities.RewardDisplayUpdate(id, 7, Display(true)),
                ], "Sentinel collected");
            }
            finally
            {
                encounter.Gate.Release();
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, action));
            }
            return true;
        }

        StateMachineData DroneStates(Encounter encounter, double now) => drone.StateMachine!
            .Set("tags_remaining", encounter.Tags).Set("drone_total_lifetime", duration)
            .SetTimer("drone_lifetime", (float)Math.Max(0, encounter.Until - now));

        Task UpdateDrone(Player player, Encounter encounter, double now) => SendWorldRecord(player, encounter.DroneId,
            InstanceEntities.StateMachineUpdate(encounter.DroneId, (byte)drone.StateMachineComponentIndex, DroneStates(encounter, now)),
            "Sentinel tags and lifetime");

        async Task<bool> Deploy(Player player, ReadOnlyMemory<byte> payload)
        {
            if (payload.Span is not ([0] or [1]) || !CanAct(player) || Find(player) is not { } encounter) return true;
            await encounter.Gate.WaitAsync();
            try
            {
                if (!CanAct(player)) return true;
                if (payload.Span is [1])
                {
                    if (encounter.Phase == Phase.Deployed)
                    {
                        await Expire(player, encounter);
                    }
                    else if (encounter.Phase == Phase.Ready)
                    {
                        await Hud(player, [0, 1, 0]);
                    }
                    else
                    {
                        await Hud(player, [0, 0, 2]);
                        await Hud(player, [3]);
                    }
                    return true;
                }
                if (encounter.Phase != Phase.Ready || MapRunOf(player) is not { } run) return true;
                byte level = (byte)Math.Clamp((int)run.Area.Level, 1, 100);
                await EnsureMonsterTypeSent(player, drone, level, () => CanAct(player));
                double now = AreaTime(player);
                (encounter.DroneX, encounter.DroneY) = player.Walk.Position(now);
                encounter.Tags = tagLimit;
                encounter.Until = now + duration;
                encounter.NextPulse = now + PulseSeconds;
                var body = new MonsterObject(encounter.DroneX, encounter.DroneY, 1, drone.ComponentsOrBase,
                    StateMachine: DroneStates(encounter, now), Team: 0, Stats: [(Stat.MaximumLife, 1), (Stat.HideMiniLifeBar, 1)])
                {
                    Chain = drone.Chain, LifeData = drone.LifeData, Blocking = false, IsMinion = true,
                    BaseData = [(MonsterObject.OwnerKey, 0, player.Id)],
                };
                uint id = player.TakeObjectId();
                var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(drone.Id, level)), body.Blob());
                await Bind(player, id);
                if (!await SendWorldCreate(player, id, () => create, "Pandemonium Sentinel", still: () => CanAct(player), wake: true))
                {
                    await Hud(player, [3]);
                    return true;
                }
                encounter.DroneId = id;
                encounter.Phase = Phase.Deployed;
                encounter.Save(player);
            }
            finally { encounter.Gate.Release(); }
            return true;
        }

        // Estimated pulse interval. Charge is spent only on a new, eligible enemy.
        const double PulseSeconds = .2;

        async Task Tick(Player player, Encounter encounter)
        {
            if (encounter.Phase != Phase.Deployed || !IsMonsterRunner(player)) return;
            double now = AreaTime(player);
            if (now < encounter.NextPulse && now < encounter.Until) return;
            if (!encounter.Gate.Wait(0)) return;
            try
            {
                if (encounter.Phase != Phase.Deployed) return;
                if (now < encounter.Until && encounter.Tags > 0)
                {
                    encounter.NextPulse = now + PulseSeconds;
                    var at = (encounter.DroneX, encounter.DroneY);
                    int before = encounter.Tags;
                    using (ProjectileMutation(player))
                        foreach (var (id, target) in player.Area.MonstersNear(at, drone.AggroRange))
                        {
                            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.WorldHidden
                                || target.Effects[Stat.CannotBeTaggedBySentinel] != 0 || target.TemporaryStats.ContainsKey(SaveKey)
                                || target.Effects[Stat.TaggedBySentinel] != 0
                                || !ClientPathfinder.InReach(at, target.Walk.Position(now), 0, drone.AggroRange, 0, player.Layout.Sight, 1))
                                continue;
                            // Sentinel empowerment persists on tagged enemies until death even after the drone expires.
                            target.SetTemporaryStats(SaveKey, Tagged);
                            if (tagVisual != 0) player.Area.Buffs.Set(id, BuffRows.Spec(tagVisual, id, null));
                            if (--encounter.Tags == 0) break;
                        }
                    if (encounter.Tags != before)
                    {
                        encounter.Save(player);
                        await UpdateDrone(player, encounter, now);
                    }
                    if (encounter.Tags > 0) return;
                }
                await Expire(player, encounter);
            }
            finally { encounter.Gate.Release(); }
        }

        async Task Expire(Player player, Encounter encounter)
        {
            encounter.Phase = Phase.Spent;
            uint id = encounter.DroneId;
            encounter.DroneId = 0;
            encounter.Save(player);
            var owner = player.Instance.PlayersSnapshot.FirstOrDefault(p => !p.Closed && !p.LeavingArea && Owner(p));
            try
            {
                if (owner is not null) await Hud(owner, [2]);
            }
            finally
            {
                if (id != 0 && !player.Closed && !player.Connection.WorldOutput.Closed)
                    await SendWorldRemoval(player, id, "Sentinel expired");
            }
            if (owner is null) return;
            // Sub 3 also resets the state to idle. Clear availability first so it cannot re-arm the button.
            await Hud(owner, [0, 0, 2]);
            await Hud(owner, [3]);
        }
    }
}
