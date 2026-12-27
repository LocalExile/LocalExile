using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string SummonTriggerbotsEffect = "SummonTriggerbots";
    public const string TriggerbotFamily = "Triggerbot";
    public const int TriggerbotCount = 2;

    // MonsterVarieties[8166] in data/client.db (3.29.3c/d): Metadata/Monsters/Skitterbot/Triggerbot.
    public const string TriggerbotVariety = "Metadata/Monsters/Skitterbot/Triggerbot";

    // BuffDefinitions[2176] triggerbots_buff (Invisible=1, SkillBuff=1, CancelOnDeath=1,
    // GrantedFlags=['triggered_skills_trigger_from_triggerbots']).
    public const ushort TriggerbotsBuffRow = 2176;

    // ActiveSkillType[36] = Triggered in data/client.db.
    const int TriggeredActiveSkillType = 36;

    public sealed class TriggerbotActor
    {
        public uint Id;
        public SpawnedMonster Monster = null!;
        public int Slot; // 0 or 1
        public double MoveOrderAt = double.NegativeInfinity;
    }

    public sealed class TriggerbotsState
    {
        public readonly List<TriggerbotActor> Bots = [];
        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int NodeHash;
        public bool HardMode;
        public bool HasGrant;
        public bool Spawning;
        public bool BuffShown;
        public bool Active => HasGrant && Bots.Count > 0;
    }

    static readonly RuleTable<Player, TriggerbotsState> TriggerbotsStates = new();

    static bool HasTriggerbotsGrant(Player player, TriggerbotsState state)
    {
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        ushort forbidden = ForbiddenPassives.GrantedFor(player) ?? 0;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked((PassiveNodesHash(passives, ascendancy) * 31 + forbidden) * 31 + TimelessReplacedHash(player));
        if (state.PassivesCount == passives.Count && state.AscendancyCount == ascendancy.Count
            && state.NodeHash == hash && state.HardMode == hardMode)
            return state.HasGrant;

        state.PassivesCount = passives.Count;
        state.AscendancyCount = ascendancy.Count;
        state.NodeHash = hash;
        state.HardMode = hardMode;
        ushort[] nodes = EffectivePassiveGrantNodes(player);
        var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes)
            .FirstOrDefault(g => g.EffectId == SummonTriggerbotsEffect);
        state.HasGrant = grant.Node != 0 && LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId);
        return state.HasGrant;
    }

    /// <summary>True when the player has active Triggerbots from Saboteur's Perfect Crime.</summary>
    public static bool HasActiveTriggerbots(Player player) =>
        player.PlayerLife > 0 && !InTown(player)
        && TriggerbotsStates.TryGetValue(player, out var state) && state.Active;

    /// <summary>Live positions of all active Triggerbots for this player (up to 2).</summary>
    public static IReadOnlyList<(int X, int Y)> TriggerbotPositions(Player player, double now)
    {
        if (!TriggerbotsStates.TryGetValue(player, out var state) || state.Bots.Count == 0) return [];
        var positions = new List<(int X, int Y)>(state.Bots.Count);
        foreach (var bot in state.Bots)
            if (player.Area.Monsters.TryGetValue(bot.Id, out var held) && ReferenceEquals(held, bot.Monster)
                && !bot.Monster.Dead && bot.Monster.Life > 0)
                positions.Add(bot.Monster.Walk.Position(now));
        return positions;
    }

    /// <summary>
    /// Computes the Saboteur Perfect Crime triggered-spell damage multiplier from
    /// <c>triggerbots_damage_+%_final_with_triggered_spells</c> (-30% in 3.29 data/client.db -> 0.70x).
    /// </summary>
    public static double TriggerbotsDamageFactor(Func<uint, int> get)
    {
        if (get(Stat.TriggeredSkillsTriggerFromTriggerbots) == 0) return 1.0;
        int pct = get(Stat.TriggerbotsDamagePlusPctFinalWithTriggeredSpells);
        return pct == 0 ? 1.0 : Math.Max(0, 1.0 + pct / 100.0);
    }

    /// <summary>
    /// Prepares the payload of an eligible triggered spell from each active Triggerbot when the trigger
    /// can replace the spell's default origin. The caller pays for the first cast and
    /// commits the shared cooldown. The second cast pays its own skill cost without using another cooldown.
    /// </summary>
    public static bool TryWrapTriggerbotsPayload(Player player, ProjectileSession session, ushort id,
        (int X, int Y) aim, Func<bool> current, SpawnedMonster? brandedTarget, uint triggerTarget,
        out Action? release, bool allowDead = false, TriggerSourceFamily family = TriggerSourceFamily.Spell,
        TriggerPayloadOptions? options = null)
    {
        release = null;
        if (!HasActiveTriggerbots(player)) return false;
        var gem = SupportedSkill(player, id);
        if (!SkillsFor(player).IsSpell(gem.Effect) || SkillsFor(player).IsAttack(gem.Effect)) return false;
        // Guard skills, self buffs, brands and Portal do not double-trigger from Triggerbots.
        if (TriggerGuardSpell(player, gem) || TriggerBrandSpell(player, gem.Effect)
            || SkillsFor(player).EffectId(gem.Effect) == "Portal") return false;

        double now = AreaTime(player);
        var positions = TriggerbotPositions(player, now);
        if (positions.Count == 0) return false;

        // A triggerbot-wrapped release must apply a one-shot cooldown recovery callback once, not once per bot.
        TriggerPayloadOptions? singleOptions = options;
        if (options?.FrostblinkRecovery is { } recovery)
        {
            bool applied = false;
            singleOptions = options with
            {
                FrostblinkRecovery = bonus =>
                {
                    if (applied) return;
                    applied = true;
                    recovery(bonus);
                },
            };
        }
        var releases = new List<Action>(positions.Count);
        var warpVolley = IsRegularLightningWarp(SkillsFor(player).EffectId(gem.Effect)) ? new LightningWarpVolley() : null;
        if (warpVolley is not null) singleOptions = (singleOptions ?? DefaultTriggerPayloadOptions) with { WarpVolley = warpVolley };
        bool announced = false;
        for (int botIndex = 0; botIndex < positions.Count; botIndex++)
        {
            var pos = positions[botIndex];
            // Only the first runnable bot announces a client 0x01ce projectile action; later bots stay server-drawn so
            // same-tick triggerbot casts do not announce a second player action for the same skill.
            var botOptions = !announced
                ? singleOptions
                : (singleOptions ?? DefaultTriggerPayloadOptions) with { ActionToken = null, AllowClientProjectileAction = false };
            var single = PrepareTriggeredPayload(player, session, id, aim, current,
                brandOrigin: pos, brandedTarget: brandedTarget, triggerTarget: triggerTarget, allowDead: allowDead,
                family: family, options: botOptions);
            if (single is not null)
            {
                announced = true;
                releases.Add(single);
            }
        }
        if (releases.Count == 0) return false;
        release = () =>
        {
            releases[0]();
            for (int i = 1; i < releases.Count && current(); i++)
            {
                if (!PayMana(player, id, out uint mana, out uint life, 100, triggered: true)) break;
                releases[i]();
                if (mana > 0 || life > 0)
                    session.Enqueue(() => SendSkillCost(player, life, "Triggerbot cost"));
            }
        };
        return true;
    }

    /// <summary>
    /// Hot-path-cheap <see cref="GameEvents.PlayerStatSources"/> contributor: adds
    /// <c>triggered_skills_trigger_from_triggerbots = 1</c> while Triggerbots are active (zero alloc when inactive).
    /// </summary>
    static Dictionary<uint, int> WithTriggerbotsStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.PlayerLife <= 0 || !TriggerbotsStates.TryGetValue(player, out var state) || !state.Active)
            return stats;
        stats[Stat.TriggeredSkillsTriggerFromTriggerbots] = 1;
        return stats;
    }

    static async Task TickTriggerbots(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !player.Connection.PlayerSent) return;
        var state = TriggerbotsStates.GetOrCreateValue(player);
        bool want = player.PlayerLife > 0 && !InTown(player) && HasTriggerbotsGrant(player, state);
        if (!want && state.Bots.Count == 0 && !state.BuffShown) return;

        List<uint>? toRemove = null;
        List<(uint Id, byte[] Packet)>? orders = null;
        bool needSpawn = false;
        bool buffChanged = false;

        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            for (int i = state.Bots.Count - 1; i >= 0; i--)
            {
                var bot = state.Bots[i];
                bool alive = player.Area.Monsters.TryGetValue(bot.Id, out var held) && ReferenceEquals(held, bot.Monster)
                    && !bot.Monster.Dead && bot.Monster.Life > 0;
                if (!want || !alive)
                {
                    if (alive)
                    {
                        player.Area.Monsters.Remove(bot.Id);
                        player.MinionOrigins.TryRemove(bot.Id, out _);
                        (toRemove ??= []).Add(bot.Id);
                    }
                    state.Bots.RemoveAt(i);
                }
            }

            if (want && state.Bots.Count < TriggerbotCount && !state.Spawning)
                needSpawn = true;

            if (want && state.Bots.Count > 0)
            {
                var ownerAt = player.Walk.Position(now);
                var nearestEnemy = player.Area.MonstersNear(ownerAt, 65)
                    .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false, Asleep: false })
                    .Select(e => (e.Key, At: e.Value.Walk.Position(now)))
                    .OrderBy(e => Dist(ownerAt, e.At))
                    .ThenBy(e => e.Key)
                    .FirstOrDefault();

                foreach (var bot in state.Bots)
                {
                    var here = bot.Monster.Walk.Position(now);
                    if (Dist(here, ownerAt) > 110)
                    {
                        var (tx, ty) = NextToPlayer(player, 0, bot.Id);
                        bot.Monster.Walk = player.NewMonsterWalk(bot.Id, tx, ty, bot.Monster.Walk.Speed, 0, false);
                        bot.MoveOrderAt = now;
                        (orders ??= []).Add((bot.Id, InstanceProtocol.Teleport(bot.Id, tx, ty, worldZ: InstanceProtocol.FollowTerrainZ)));
                        continue;
                    }
                    if (now - bot.MoveOrderAt < 0.25) continue;
                    int offsetX = bot.Slot == 0 ? -8 : 8;
                    int offsetY = bot.Slot == 0 ? 6 : -6;
                    var goal = nearestEnemy.Key != 0
                        ? (nearestEnemy.At.X + offsetX / 2, nearestEnemy.At.Y + offsetY / 2)
                        : (ownerAt.X + offsetX, ownerAt.Y + offsetY);
                    if (!player.Layout.WalkableFor(goal.Item1, goal.Item2, 0))
                        goal = nearestEnemy.Key != 0 ? nearestEnemy.At : ownerAt;
                    if (Dist(here, goal) > 6)
                    {
                        bot.Monster.Walk.Order(goal.Item1, goal.Item2, now);
                        bot.MoveOrderAt = now;
                        (orders ??= []).Add((bot.Id, InstanceProtocol.ActionStarted(bot.Id, here.X, here.Y,
                            goal.Item1, goal.Item2, 0x2909, 0xffff, player.MonsterOrderFlags)));
                    }
                }
            }

            bool showBuff = want && state.Bots.Count > 0;
            if (showBuff != state.BuffShown)
            {
                state.BuffShown = showBuff;
                buffChanged = true;
                if (showBuff) player.Area.Buffs.Set(player.Id, new(TriggerbotsBuffRow, player.Id));
                else player.Area.Buffs.Clear(player.Id, TriggerbotsBuffRow, player.Id);
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }

        if (toRemove is not null)
            foreach (uint id in toRemove)
                await SendWorldRemoval(player, id, $"0x02bd triggerbot 0x{id:x} removed");

        if (orders is not null)
            foreach (var (id, pkt) in orders)
                await SendWorldRecord(player, id, pkt, null);

        if (needSpawn)
            await SpawnMissingTriggerbotsAsync(player, state);

        if (buffChanged && !player.Closed && !player.LeavingArea)
            await SendCharacterStats(player, PlayerStatChange.Sources);
    }

    static async Task SpawnMissingTriggerbotsAsync(Player player, TriggerbotsState state)
    {
        if (state.Spawning || !CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player))
            return;
        if (Monsters.Find(TriggerbotVariety) is not { Supported: true } variety) return;
        state.Spawning = true;
        var rules = CombatLifetime;
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules)
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !InTown(player)
            && HasTriggerbotsGrant(player, state);
        try
        {
            byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
            for (int slot = 0; slot < TriggerbotCount && Current(); slot++)
            {
                bool occupied;
                using (ProjectileMutation(player, advance: false))
                    occupied = state.Bots.Any(b => b.Slot == slot);
                if (occupied) continue;
                var at = NextToPlayer(player, 0);
                int capturedSlot = slot;
                await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
                    friendly: true, log: false, scripted: true, nonBlocking: true,
                    placement: MonsterPlacement.Established,
                    extraStats: SkitterMinionStats,
                    ownedCurrent: Current,
                    owned: (actorId, monster) =>
                    {
                        using (ProjectileMutation(player, advance: false))
                        {
                            monster.NoRewards = true;
                            monster.EntranceGrace = true;
                            monster.Attack = null;
                            state.Bots.Add(new TriggerbotActor
                            {
                                Id = actorId,
                                Monster = monster,
                                Slot = capturedSlot,
                                MoveOrderAt = AreaTime(player),
                            });
                        }
                    });
            }
            bool sendBuffStats = false;
            using (ProjectileMutation(player, advance: false))
            {
                if (Current() && state.Bots.Count > 0 && !state.BuffShown)
                {
                    state.BuffShown = true;
                    player.Area.Buffs.Set(player.Id, new(TriggerbotsBuffRow, player.Id));
                    MarkPlayerStats(player, PlayerStatStep.Sources);
                    sendBuffStats = true;
                }
            }
            if (sendBuffStats)
                await SendCharacterStats(player, PlayerStatChange.Sources);
        }
        finally
        {
            state.Spawning = false;
        }
    }

    static void ClearTriggerbots(Player player)
    {
        if (!TriggerbotsStates.TryGetValue(player, out var state)) return;
        if (player.Area is not null)
        {
            foreach (var bot in state.Bots)
            {
                player.Area.Monsters.Remove(bot.Id);
                player.MinionOrigins.TryRemove(bot.Id, out _);
                player.RetiredCombatObjects.Add(bot.Id);
            }
            if (state.BuffShown)
                player.Area.Buffs.Clear(player.Id, TriggerbotsBuffRow, player.Id);
        }
        state.Bots.Clear();
        state.BuffShown = false;
        TriggerbotsStates.Remove(player);
    }
}
