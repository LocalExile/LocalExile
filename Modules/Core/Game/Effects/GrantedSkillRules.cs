using System.Text.Json;
using GameServer.Core.World;
using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// Skills an item grants that are triggered, not cast ("Trigger Level 10 Assassin's Mark when you Hit a Rare or Unique
/// Enemy and have no Mark"). The trigger is a stat of the granted skill itself, so each such skill is a carrier of the
/// effect rules ("carrier":"skill"): a row keyed by the trigger stat says when it fires, the skill's own data gives its
/// cooldown, and the "skill" effect kind releases it through an executor. An executor says which granted skills it
/// can release and does it; a skill with a rule and an executor is one of the Actor's skills (WornGrantedSkillsOf),
/// as the game lists it, and cannot be used by hand (TriggerOnlyReason). A module or mod adds executors with
/// <see cref="Game.RegisterTriggeredSkillExecutor"/>; a triggered skill without one stays unlisted and does nothing.
/// </summary>
public static partial class Game
{
    public const string SkillCarrier = "skill";

    /// <summary>Releases one kind of item-triggered skill. Accepts: whether it can release this granted effect.
    /// Run: release it for the event that fired the rule (often inside the Monsters lock: quick, no sends or waits).</summary>
    public sealed record TriggeredSkillExecutor(string Name, Func<Player, WornGrantedSkills.Grant, bool> Accepts,
        Action<EffectRules.Fire, WornGrantedSkills.Grant> Run)
    {
        /// <summary>For a "worn" rule: starts the skill as something that is on while its item is worn (an aura, a
        /// pulse), until the given test turns false. Null for an executor that only answers events.</summary>
        public Action<EffectRules.Standing, WornGrantedSkills.Grant>? Stand { get; init; }
    }

    static TriggeredSkillExecutor[] _triggeredSkillExecutors = [];
    static readonly object TriggeredSkillGate = new();

    public static IDisposable RegisterTriggeredSkillExecutor(TriggeredSkillExecutor executor)
    {
        lock (TriggeredSkillGate)
            _triggeredSkillExecutors = [.. _triggeredSkillExecutors.Where(e => e.Name != executor.Name), executor];
        return new TriggeredSkillHandle(() =>
        {
            lock (TriggeredSkillGate)
                _triggeredSkillExecutors = [.. _triggeredSkillExecutors.Where(e => !ReferenceEquals(e, executor))];
        });
    }

    sealed class TriggeredSkillHandle(Action dispose) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose();
        }
    }

    static TriggeredSkillExecutor? TriggeredSkillExecutorFor(Player player, WornGrantedSkills.Grant grant)
    {
        foreach (var executor in Volatile.Read(ref _triggeredSkillExecutors))
            if (executor.Accepts(player, grant)) return executor;
        return null;
    }

    // A granted skill's own stats by name: read on every stat build for every triggered grant worn, so kept for each
    // (skill catalog, effect, level).
    static readonly ConcurrentDictionary<(SkillCatalog Skills, int Effect, int Level), Dictionary<uint, int>> GrantedSkillStats = new();
    static Dictionary<uint, int> GrantedSkillStatsOf(Player player, WornGrantedSkills.Grant grant) =>
        GrantedSkillStats.GetOrAdd((SkillsFor(player), grant.Effect, grant.Level), static key =>
        {
            var stats = new Dictionary<uint, int>();
            foreach (var (stat, value) in key.Skills.EffectStats(key.Effect, key.Level)) stats[stat] = value;
            return stats;
        });

    /// <summary>Whether this item-granted skill is triggered by an effect rule: an executor can release it and a
    /// loaded rule is turned on by one of its stats. (The client's "manually cast" flag does not tell: it is set on the
    /// triggered marks too.)</summary>
    public static bool RuleTriggeredGrant(Player player, WornGrantedSkills.Grant grant)
    {
        if (grant.Support || !EffectRules.HasCarrierRules(player, SkillCarrier)
            || TriggeredSkillExecutorFor(player, grant) is null) return false;
        // Asked for every worn grant whenever the skill list is read: the rule lookup is remembered for the loaded rules.
        var key = (SkillsFor(player), grant.Effect, grant.Level, EffectRules.CarrierRulesKey(player));
        if (RuleTriggered.TryGetValue(key, out bool known)) return known;
        var stats = GrantedSkillStatsOf(player, grant);
        bool triggered = EffectRules.CarrierRuleFor(player, SkillCarrier, stat => stats.GetValueOrDefault(stat), grant.EffectId);
        if (RuleTriggered.Count > 4096) RuleTriggered.Clear();
        RuleTriggered[key] = triggered;
        return triggered;
    }
    static readonly ConcurrentDictionary<(SkillCatalog Skills, int Effect, int Level, int Rules), bool> RuleTriggered = new();

    /// <summary>The worn, active, rule-triggered granted skills as carriers of the effect rules. Empty, and nothing
    /// read, while no loaded rule names the carrier.</summary>
    public static IReadOnlyList<EffectRules.Source> TriggeredSkillSources(Player player)
    {
        if (!EffectRules.HasCarrierRules(player, SkillCarrier)) return [];
        var grants = AllWornGrantedSkillsOf(player);
        if (grants.Count == 0) return [];
        List<EffectRules.Source>? sources = null;
        foreach (var grant in grants)
        {
            if (grant.Support || IsInactive(player, grant.Host)
                || !LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId) || TriggeredSkillExecutorFor(player, grant) is null) continue;
            var stats = GrantedSkillStatsOf(player, grant);
            (sources ??= []).Add(new(SkillCarrier, (grant.Identity, grant.EffectsPerLevelRow),
                key => stats.GetValueOrDefault(key),
                new Dictionary<string, double>
                {
                    ["cooldown"] = SkillsFor(player).CooldownMs(grant.Effect, grant.Level) / 1000.0,
                    ["uses"] = Math.Max(1, SkillsFor(player).CooldownUses(grant.Effect, grant.Level)),
                    ["level"] = grant.Level,
                }, grant, $"{grant.EffectId} (level {grant.Level})") { Name = grant.EffectId });
        }
        return sources ?? (IReadOnlyList<EffectRules.Source>)[];
    }

    /// <summary>The carrier of a rule whose stat belongs to its item (a local stat): each worn item.</summary>
    public const string ItemCarrier = "item";
    static readonly Dictionary<string, double> NoSourceData = [];

    // An item's own (local) stats as its lines state them, added up per stat. Not ItemModStats.Local: that sum is for
    // what the item itself is (its armour, its attack speed) and leaves out the lines that speak about other creatures
    // ("Nearby Enemies have ..."), which are exactly the ones a rule gives away. A line's value is taken as rolled.
    static readonly RuleTable<Item, Dictionary<uint, int>> OwnLines = new();
    static Dictionary<uint, int> OwnLinesOf(Item item, ModCatalog mods)
    {
        var lines = new Dictionary<uint, int>();
        foreach (var mod in item.Mods)
            if (mods.ByHash(mod.Hash) is { } row)
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                    if (row.Stats[s].Local) lines[row.Stats[s].Id] = ActorScale.Saturate((long)lines.GetValueOrDefault(row.Stats[s].Id) + mod.Values[s]);
        return lines;
    }

    /// <summary>Everything of the player that can turn a carrier's rules on: item-granted skills, worn items and flasks
    /// (utility, life, mana, hybrid), area/map/scarab modifiers, allocated passives, and active buffs.</summary>
    public static IReadOnlyList<EffectRules.Source> RuleSources(Player player)
    {
        var skills = TriggeredSkillSources(player);
        List<EffectRules.Source>? all = null;
        if (EffectRules.HasCarrierRules(player, ItemCarrier))
        {
            var mods = ItemsFor(player).Mods;
            foreach (var (slot, worn) in ItemsOf(player).EquipmentSnapshot())
            {
                if (IsInactive(player, worn.Id)) continue;
                var item = worn.Item;
                var lines = OwnLines.GetValue(item, i => OwnLinesOf(i, mods));
                if (lines.Count == 0) continue;
                int Get(uint key) => lines.GetValueOrDefault(key);
                if (!EffectRules.CarrierRuleFor(player, ItemCarrier, Get)) continue;
                // The key tells two worn items apart and changes when the item itself does (a new roll is a new item).
                (all ??= [.. skills]).Add(new(ItemCarrier, (worn.Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item)),
                    Get, NoSourceData, item, $"worn item 0x{worn.Id:x}") { ItemId = worn.Id, Slot = slot });
            }
            var socketed = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
            if (socketed.Count > 0)
            {
                var tree = PassivesFor(player);
                var catalog = ItemsFor(player);
                var selection = player.Character.MainAscendancy.Selection;
                bool suppressOrdinary = SuppressOrdinaryJewels(player, tree, selection);
                var family = selection?.Family ?? AscendancyFamily.Normal;
                ushort[] allNodes = [.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. player.Character.DescendancyNodes];
                var allocated = allNodes.ToHashSet();
                ushort[]? allClusters = null;
                Dictionary<int, int>? pathCounts = null;
                foreach (var jewel in socketed)
                {
                    if (IsInactive(player, jewel.Id)) continue;
                    if (IsCharm(jewel.Item))
                    {
                        if (tree.CharmNodeForSlot(jewel.X) is not { } charmNode || !allocated.Contains(charmNode))
                            continue;
                    }
                    else
                    {
                        bool normal = IsNormalJewel(jewel.Item);
                        if (normal && suppressOrdinary) continue;
                        if (!normal && (ClusterSize(jewel.Item) is null || !HasImplicitMods(jewel.Item))) continue;
                        bool inTree = tree.JewelNodeForSlot(jewel.X) is { } node && allocated.Contains(node);
                        if (!inTree && !ClusterSlotOpen(player, jewel.X)) continue;
                    }
                    var item = jewel.Item;
                    var lines = OwnLines.GetValue(item, i => OwnLinesOf(i, mods));
                    if (lines.Count == 0) continue;
                    int pathPerNode = lines.GetValueOrDefault(JewelPathEffects.EffectStat);
                    long pathPercent = 0;
                    if (pathPerNode != 0)
                    {
                        allClusters ??= [.. player.Character.ClusterPassives.Order()];
                        pathCounts ??= JewelPathEffects.PathCounts(player, tree, catalog, family, allNodes, allClusters, socketed);
                        pathPercent = (long)pathPerNode * pathCounts.GetValueOrDefault(jewel.X);
                    }
                    int Get(uint key)
                    {
                        int raw = lines.GetValueOrDefault(key);
                        if (raw == 0 || pathPercent == 0
                            || key is JewelPathEffects.EffectStat
                                or Stat.LocalMtxWeaponEffectSoulStunEffect
                                or Stat.LocalMtxBeeSwarmOnHit
                            || ModScaling.Unscalable(key))
                            return raw;
                        return (int)Math.Clamp(decimal.Floor((decimal)raw * (100m + pathPercent) / 100m), int.MinValue, int.MaxValue);
                    }
                    if (!EffectRules.CarrierRuleFor(player, ItemCarrier, Get)) continue;
                    (all ??= [.. skills]).Add(new(ItemCarrier, (jewel.Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item), pathPercent),
                        Get, NoSourceData, item, $"jewel 0x{jewel.Id:x}") { ItemId = jewel.Id, Slot = PlayerInventories.PassiveJewels });
                }
            }
            // The flasks in the flask bar: each carries its "when used" rules, and its "during Effect" rules while
            // active (both utility flasks and recovering life/mana/hybrid flasks), scaled by flask effect.
            var playerStats = CurrentFrameStatSources(player);
            int playerLevel = Math.Max(1, player.Pools.Level);
            double now = AreaTime(player);
            foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
            {
                var item = flask.Item;
                var lines = OwnLines.GetValue(item, i => OwnLinesOf(i, mods));
                if (lines.Count == 0) continue;
                bool isUtilityActive = player.UtilityFlaskEffects.ActiveAt(flask.Id, now) || player.MagebloodBuffs.ContainsKey(flask.Id);
                bool active = isUtilityActive || player.FlaskEffects.IsActive(flask.Id, now);
                double scale = 1;
                if (active && playerStats is not null)
                    scale = FlaskEffectScaling.Multiplier(k => playerStats.GetValueOrDefault(k), playerLevel,
                        lines.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct),
                        item.Rarity == ItemRarity.Magic && isUtilityActive ? playerStats.GetValueOrDefault(Stat.MagicUtilityFlaskEffectPlusPct) : 0);
                int Get(uint key)
                {
                    int raw = lines.GetValueOrDefault(key);
                    if (raw == 0 || scale == 1
                        || key is Stat.LocalMtxWeaponEffectSoulStunEffect or Stat.LocalMtxBeeSwarmOnHit
                        || ModScaling.Unscalable(key))
                        return raw;
                    return (int)Math.Truncate(raw * scale);
                }
                if (!EffectRules.CarrierRuleFor(player, ItemCarrier, Get)) continue;
                IReadOnlyDictionary<string, double> flaskData = scale == 1
                    ? NoSourceData
                    : new Dictionary<string, double> { ["effect"] = scale * 100 };
                (all ??= [.. skills]).Add(new(ItemCarrier, (flask.Id, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item), (int)Math.Round(scale * 1000)),
                    Get, flaskData, item, $"flask 0x{flask.Id:x}")
                    { ItemId = flask.Id, Slot = PlayerInventories.Flask, Standing = active });
            }
        }
        all = AppendExtraRuleSources(player, skills, all);
        all = EffectRules.AppendRegisteredSources(player, skills, all);
        return all ?? skills;
    }

    // The Actor skill of a granted skill: its id is what the cost, the supports and the client know it by.
    static (ushort Id, SupportedGem Gem)? ActorSkillOf(Player player, WornGrantedSkills.Grant grant)
    {
        foreach (var skill in GemSkillEffects(player))
            if (skill.Effect == grant.Effect && SupportedSkill(player, skill.Id) is { } gem && gem.WornGrant == grant) return (skill.Id, gem);
        return null;
    }

    /// <summary>A curse or mark by its family: an item's triggered variant ("AssassinsMarkTriggered") is the curse it
    /// names, with the same effect on its target.</summary>
    public static string CurseFamily(string? effectId)
    {
        const string triggered = "Triggered";
        if (effectId is null) return "";
        return !CurseCatalog.All.ContainsKey(effectId) && effectId.EndsWith(triggered, StringComparison.Ordinal)
            && CurseCatalog.All.ContainsKey(effectId[..^triggered.Length]) ? effectId[..^triggered.Length] : effectId;
    }

    static void EnsureTriggeredSkills()
    {
        EffectRules.RegisterCarrier(SkillCarrier);
        EffectRules.RegisterCarrier(ItemCarrier);

        // Releases the granted skill whose stat turned the rule on, "at" the event's monster (the hit or killed one),
        // the character itself ("self"), or resolved ground point(s) ("ground"). What it releases can hit and kill, so
        // the loop guard applies (Chains): by default a triggered skill's own hits and kills trigger no further skill.
        EffectRules.Register(skillKind = new("skill", ["count", "radius"], ["at", "ground_at", "ground_of"], fire =>
        {
            if (fire.Source?.Thing is not WornGrantedSkills.Grant grant || TriggeredSkillExecutorFor(fire.Conn, grant) is not { } executor) return;
            executor.Run(fire, grant);
        }, (parameter, word) => parameter switch
        {
            "at" => word is "monster" or "self" or "ground",
            "ground_at" => word is "self" or "enemy" or "random",
            "ground_of" => word is "self" or "enemy",
            _ => true,
        })
        {
            Chains = true,
            Defaults = new Dictionary<string, double> { ["count"] = 1, ["radius"] = 0 },
            NameDefaults = new Dictionary<string, string> { ["at"] = "monster", ["ground_at"] = "self", ["ground_of"] = "self" },
            // A "worn" rule: the skill is on while its item is worn, as its executor has it (an aura, a pulse).
            Stand = standing =>
            {
                if (standing.Source?.Thing is WornGrantedSkills.Grant grant) TriggeredSkillExecutorFor(standing.Conn, grant)?.Stand?.Invoke(standing, grant);
            },
        });

        // A skill that is only a carrier for other effects of a "worn" rule (effect_skills how "worn": Blinding Aura,
        // whose rule gives a stat): nothing to release.
        RegisterTriggeredSkillExecutor(new("worn", (p, grant) => EffectSkillRowOf(grant.EffectId, LeagueFor(p))?.How == "worn", (_, _) => { })
        { Stand = (_, _) => { } });

        // A damage-over-time aura that is on while its item is worn (effect_skills how "aura": Death Aura): the skill's
        // own "<type> damage to deal per minute" to the hostile monsters within the row's radius, each wearing the row's
        // buff (art: a BuffDefinitions Id). A DamageAura, as Righteous Fire's burn is.
        RegisterTriggeredSkillExecutor(new("aura", (p, grant) => EffectSkillRowOf(grant.EffectId, LeagueFor(p))?.How == "aura", (_, _) => { })
        {
            Stand = (standing, grant) =>
            {
                var player = standing.Conn;
                if (EffectSkillRowOf(grant.EffectId, LeagueFor(player)) is not { } row) return;
                var own = GrantedSkillStatsOf(player, grant);
                var perMinute = new[]
                {
                    (DamageType.Physical, Stat.BasePhysicalDamageToDealPerMinute), (DamageType.Fire, Stat.BaseFireDamageToDealPerMinute),
                    (DamageType.Cold, Stat.BaseColdDamageToDealPerMinute), (DamageType.Lightning, Stat.BaseLightningDamageToDealPerMinute),
                    (DamageType.Chaos, Stat.BaseChaosDamageToDealPerMinute),
                }.Select(t => (Type: t.Item1, PerSecond: own.GetValueOrDefault(t.Item2) / 60d)).FirstOrDefault(t => t.PerSecond > 0);
                if (perMinute.PerSecond <= 0) return;
                // The row's art: the buff the monsters inside wear, then after a comma the buff its wearer states as the
                // aura's source (usually the same row: the client draws the row's aura effect around a source and its
                // other effect on those inside; stated as an ordinary buff the wearer got the victims' effect).
                string[] buffs = (row.Art ?? "").Split(',', StringSplitOptions.TrimEntries);
                ushort buffRow = 0, ownRow = 0;
                foreach (var definition in ClientTables.Table("BuffDefinitions"))
                {
                    if (definition.Text("Id") == buffs[0]) buffRow = (ushort)definition.Index;
                    if (buffs.Length > 1 && definition.Text("Id") == buffs[1]) ownRow = (ushort)definition.Index;
                }
                // A third part: the art of a circle drawn on the ground around the wearer at the aura's radius (a
                // MiscAnimated Id or an .ao path), so the player sees where it ends. The buff's own aura effect is only a
                // small swirl on the character (seen 2026-11-23).
                string? ringAo = buffs.Length > 2 && buffs[2].Length > 0 ? EffectArtAo(buffs[2]) : null;
                int radius = row.Radius ?? 30;
                ushort skill = ActorSkillOf(player, grant)?.Id ?? 0;
                var auraArea = player.Area;
                var tracked = new TrackedDamageAura(player, auraArea, ownRow, grant.EffectId);
                void RemoveRingAndBuff()
                {
                    if (tracked.Shown && auraArea is not null)
                    {
                        auraArea.Buffs.Clear(player.Id, ownRow, player.Id, auraSource: true);
                        tracked.Shown = false;
                    }
                    if (tracked.RingId != 0 && auraArea is not null)
                    {
                        uint gone = tracked.RingId;
                        tracked.RingId = 0;
                        PurgeAuraRing(player, auraArea, gone, grant.EffectId);
                    }
                }
                lock (TrackedDamageAuraGate)
                {
                    PruneTrackedAurasLocked();
                    TrackedDamageAuras.Add((tracked, RemoveRingAndBuff));
                }
                Console.WriteLine($"[gateway] {player.Connection.Remote} {grant.EffectId} is on while worn: {perMinute.PerSecond:0.#} {perMinute.Type} damage a second within {radius} cells");
                StartDamageAura(player, new DamageAura
                {
                    Name = grant.EffectId, Radius = () => radius, BuffRow = buffRow, Skill = skill, Marks = [],
                    Running = () =>
                    {
                        if (standing.On() && !player.Closed && !player.LeavingArea) return true;
                        RemoveRingAndBuff();
                        UntrackDamageAura(tracked);
                        return false;
                    },
                    // In the area's frame: the wearer's own buff is stated once the aura runs.
                    Valid = () =>
                    {
                        if (player.PlayerLife <= 0 || InTown(player) || player.Closed || player.LeavingArea)
                        {
                            RemoveRingAndBuff();
                            return true;
                        }
                        if (!tracked.Shown && ownRow != 0)
                        {
                            auraArea.Buffs.Set(player.Id, new(ownRow, player.Id, skill, AuraSource: true, DisplayState: 0));
                            tracked.Shown = true;
                        }
                        if (tracked.RingId == 0 && ringAo is not null)
                        {
                            uint id = tracked.RingId = player.TakeObjectId();
                            var at = player.Walk.Position(AreaTime(player));
                            float scale = AreaArtScale(radius, ringAo);
                            // Its parent is the wearer: the circle goes where the character goes.
                            var circle = new EffectObject(at.X, at.Y, ringAo) { Awake = true, Parent = player.Id, Scale = scale };
                            _ = SendWorldCreate(player, id,
                                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), circle.Blob()),
                                $"0x02bb {grant.EffectId}'s circle 0x{id:x} {buffs[2]} at ({at.X}, {at.Y}), scale {scale:0.###} for radius {radius}", wake: true);
                        }
                        return true;
                    },
                    Active = () => player.PlayerLife > 0 && !InGracePeriod(player) && !InTown(player),
                    SourceCurrent = () => standing.On() && !player.Closed && !player.LeavingArea && player.PlayerLife > 0,
                    Damage = seconds =>
                    {
                        var stats = CharacterPlayerStats(player);
                        return (new SkillDamageContext(SkillHitKind.Spell, stats).OverTime(new DamageOverTime(perMinute.Type, perMinute.PerSecond, seconds)), stats, default(KillLootSupport));
                    },
                });
            },
        });

        // A curse or mark on the monster of the event (the one hit): paid for like a cast, and never on a corpse.
        RegisterTriggeredSkillExecutor(new("curse", (_, grant) => CurseCatalog.All.ContainsKey(CurseFamily(grant.EffectId)),
            (fire, grant) =>
            {
                var player = fire.Conn;
                if (fire.Event.Monster is not { } monster) return;
                
                {
                    if (monster.Dead || monster.Life == 0 || !monster.Hostile || player.PlayerLife == 0
                        || ActorSkillOf(player, grant) is not var (id, gem) || !gem.RequirementsMet
                        || !PayMana(player, id, out uint mana, out uint life, 100, triggered: true)) return;
                    ApplyCurseLocked(player, monster, id, AreaTime(player), false, gem,
                        CharacterPlayerStats(player), 0, 1,
                        endTrigger: CurseCatalog.All[CurseFamily(grant.EffectId)].Mark
                            ? null : DoomBlastForCastLocked(player, gem));
                    if (mana > 0 || life > 0)
                        ProjectilesFor(player).Enqueue(() => SendSkillCost(player, life, $"{grant.EffectId} cost"));
                }
            }));

        // A minion the item's skill summons, beside the character or where the event's monster stood: the summon
        // routine of the gems (CastSummon through ReleaseTriggeredSummon), for a skill the summon catalog knows.
        RegisterTriggeredSkillExecutor(new("summon", (_, grant) => SummonData.Find(grant.EffectId) is not null,
            (fire, grant) =>
            {
                var player = fire.Conn;
                ushort id; (int X, int Y) aim; uint mana, life;
                
                {
                    if (player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea || InTown(player)
                        || ActorSkillOf(player, grant) is not var (actor, gem) || !gem.RequirementsMet
                        || GemSkillInstanceDisabled(player, gem.Effect, actor, triggered: true) is not null) return;
                    double now = AreaTime(player);
                    if (fire.Word("at") == "ground")
                    {
                        var targets = GroundPointsLocked(player, fire.Event, fire.Word("ground_at") ?? "self", fire.Word("ground_of") ?? "self", 1, fire.Number("radius"), now);
                        if (targets.Length == 0) return;
                        aim = targets[0];
                    }
                    else aim = fire.Word("at") == "self" ? player.Walk.Position(now)
                        : fire.Event.Monster is { } monster ? monster.Walk.Position(now)
                        : fire.Event is ChargeEvent.SkillUse { At: { } spot } ? spot : player.Walk.Position(now);
                    if (!PayMana(player, actor, out mana, out life, 100, triggered: true)) return;
                    id = actor;
                }
                int depth = fire.Event.Depth + 1;
                var lifetime = CombatLifetime;
                var session = ProjectilesFor(player);
                bool Current() => session.Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                    && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && !player.Paused && player.PlayerLife > 0
                    && StillWornActive(player, grant);
                session.Enqueue(async () =>
                {
                    if (!Current()) return;
                    using var triggered = EnterTriggered(depth);
                    await ReleaseTriggeredSummon(player, session, id, aim, Current);
                    if (mana > 0 || life > 0) await SendSkillCost(player, life, $"{grant.EffectId} cost");
                });
            }));

        // A skill that makes a ground effect (effect_skills how "ground", art: the ground's kind): consecrated ground
        // where a critical strike landed (Gifts from Above), shocked ground under the character when hit (Ylfeban's
        // Trickery). The ground is one of the flask grounds, so it acts and is drawn as those are.
        RegisterTriggeredSkillExecutor(new("ground", (p, grant) => TriggeredGroundOf(grant.EffectId, LeagueFor(p)) is not null,
            (fire, grant) =>
            {
                var player = fire.Conn;
                if (TriggeredGroundOf(grant.EffectId, LeagueFor(player)) is not var (kind, row)) return;
                if (player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea || InTown(player)
                    || ActorSkillOf(player, grant) is not var (actor, gem) || !gem.RequirementsMet
                    || GemSkillInstanceDisabled(player, gem.Effect, actor, triggered: true) is not null) return;
                double now = AreaTime(player);
                (int X, int Y)[] points;
                if (fire.Word("at") == "ground")
                    points = GroundPointsLocked(player, fire.Event, fire.Word("ground_at") ?? "self", fire.Word("ground_of") ?? "self",
                        fire.Number("count"), fire.Number("radius"), now);
                else
                {
                    var single = player.Walk.Position(now);
                    if (fire.Word("at") != "self" && fire.Event.Monster is { } monster && kind != FlaskGrounds.Kind.ShockedGround)
                        single = monster.Walk.Position(now);
                    points = [single];
                }
                if (points.Length == 0) return;
                if (!PayMana(player, actor, out uint mana, out uint life, 100, triggered: true)) return;
                var own = SupportedSkill(player, actor).Stats;
                var playerStats = CharacterPlayerStats(player);
                double seconds = SkillDurationModifiers.Seconds(GolemStat(own, Stat.BaseSkillEffectDuration), key => GolemStat(playerStats, key), key => GolemStat(own, key));
                if (seconds <= 0) seconds = row.Seconds;
                int radius = SkillRadius(player, row.Radius ?? 12, gem.Stats, spell: true, gem.Effect);
                // Consecrated Ground made by the character: main's own creation (its Zealotry and flask modifiers).
                foreach (var at in points)
                    player.FlaskGrounds.Add(kind == FlaskGrounds.Kind.ConsecratedGround
                        ? CreateOwnConsecratedGroundLocked(player, at, radius, now + seconds, playerStats)
                        : new(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius), 0));
                PresentNearby(player);
                if (mana > 0 || life > 0)
                    ProjectilesFor(player).Enqueue(() => SendSkillCost(player, life, $"{grant.EffectId} cost"));
                Console.WriteLine($"[gateway] {grant.EffectId}: {kind} at ({points[0].X}, {points[0].Y}){(points.Length > 1 ? $" x{points.Length}" : "")} radius {radius} for {seconds:0.##} s");
            }));
        // A skill that gives its user a buff (effect_buffs): the skill's own routine (Blood Rage's, with its degeneration
        // and its refresh on kill), or a timed buff with the row's values for the skill's duration.
        RegisterTriggeredSkillExecutor(new("buff", (p, grant) => TriggeredBuffOf(grant.EffectId, LeagueFor(p)) is not null,
            (fire, grant) =>
            {
                var player = fire.Conn;
                if (TriggeredBuffOf(grant.EffectId, LeagueFor(player)) is not { } row) return;
                if (player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea || InTown(player)
                    || ActorSkillOf(player, grant) is not var (actor, gem) || !gem.RequirementsMet
                    || GemSkillInstanceDisabled(player, gem.Effect, actor, triggered: true) is not null) return;
                if (!PayMana(player, actor, out uint mana, out uint life, 100, triggered: true)) return;
                var own = SupportedSkill(player, actor).Stats;
                int Own(uint key) => GolemStat(own, key);
                Func<Player, ushort, Task>? routine = null;
                BuffSpec? spec = null;
                double seconds = 0;
                if (row.Routine is { } name)
                {
                    lock (TriggeredSkillGate) routine = buffRoutines.GetValueOrDefault(name);
                    if (routine is null) return;
                }
                else
                {
                    var playerStats = CharacterPlayerStats(player);
                    seconds = row.Seconds ?? SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => GolemStat(playerStats, key), Own);
                    spec = new(row.Buff!, row.Row, [.. row.Stats.Select(s => (s.Key, s.From is uint from ? Own(from) : s.Value)).Where(s => s.Item2 != 0)]);
                }
                var lifetime = CombatLifetime;
                var session = ProjectilesFor(player);
                session.Enqueue(async () =>
                {
                    if (!session.Active || !CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || player.Closed
                        || player.LeavingArea || player.PlayerLife == 0) return;
                    if (routine is not null) await routine(player, actor);
                    else
                    {
                        GainTimedBuff(player, spec!, seconds);
                        Console.WriteLine($"[gateway] {player.Connection.Remote} {grant.EffectId} triggered by its item: {spec!.Id} for {seconds:0.##} s");
                    }
                    if (mana > 0 || life > 0) await SendSkillCost(player, life, $"{grant.EffectId} cost");
                });
            }));

        // One area hit of a spell, where the event's monster stands (around the player for a skill that targets
        // itself, SpellCentre): the triggered action goes to the client, which draws the skill, and the hit lands at
        // once (AreaSkillHit's immediate form, as a trigger gem's Ice Nova). Only the skills named in
        // effect_skills table (how "area"): a ground effect, a chain or a storm is not one hit because its stat set
        // has damage. A row may ask for several hits (hits, every, spread): a storm's bolts around the spot.
        TriggeredSkillExecutor area = null!;
        area = new("area", (p, grant) => grant.EffectId != ShieldShatterEffect && TriggeredAreaOf(grant.EffectId, LeagueFor(p)) is not null,
            (fire, grant) =>
            {
                var player = fire.Conn;
                if (TriggeredAreaOf(grant.EffectId, LeagueFor(player)) is not { } area) return;
                ushort id; (int X, int Y) from, aim; uint mana, life; uint? targetId = null; int? radius = null; DamagePacket? baseExtra;
                
                {
                    if (player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea || InTown(player)
                        || ActorSkillOf(player, grant) is not var (actor, gem) || !gem.RequirementsMet
                        || GemSkillInstanceDisabled(player, gem.Effect, actor, triggered: true) is not null) return;
                    double now = AreaTime(player);
                    from = player.Walk.Position(now);
                    aim = from;
                    if (fire.Word("at") == "ground")
                    {
                        var targets = GroundPointsLocked(player, fire.Event, fire.Word("ground_at") ?? "self", fire.Word("ground_of") ?? "self", 1, fire.Number("radius"), now);
                        if (targets.Length == 0) return;
                        aim = targets[0];
                    }
                    else if (fire.Word("at") != "self" && fire.Event.Monster is { } monster)
                    {
                        aim = monster.Walk.Position(now);
                        foreach (var (objectId, known) in player.Area.Monsters)
                            if (ReferenceEquals(known, monster)) { targetId = objectId; break; }
                    }
                    // A skill use has no monster: the skill goes off where that use was aimed.
                    else if (fire.Word("at") != "self" && fire.Event is ChargeEvent.SkillUse { At: { } spot }) aim = spot;
                    baseExtra = TriggeredBaseExtra(player, gem);
                    // Where the skill itself goes off: a self-targeted one around the character wherever it was aimed
                    // (SpellCentre), so its art and each of a storm's hits are placed from there.
                    aim = SpellCentre(player, gem.Effect, from, aim);
                    // A row's radius is a base radius: the character's area stats grow it as they do the skill's own.
                    if (area.Radius is int baseRadius)
                        radius = SkillRadius(player, baseRadius, gem.Stats, SkillsFor(player).IsSpell(gem.Effect), gem.Effect);
                    if (!PayMana(player, actor, out mana, out life, 100, triggered: true)) return;
                    id = actor;
                }
                var skill = GemSkillEffects(player).FirstOrDefault(s => s.Id == id);
                if (skill.Name is null) return;
                int depth = fire.Event.Depth + 1;
                var lifetime = CombatLifetime;
                var session = ProjectilesFor(player);
                bool Current() => session.Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                    && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && !player.Paused && player.PlayerLife > 0
                    && StillWornActive(player, grant);
                session.Enqueue(async () =>
                {
                    if (!Current()) return;
                    using var triggered = EnterTriggered(depth);
                    // How the client is told (TriggeredAreaDraw): which form of the action draws these skills is being
                    // found out in game, so every form is a setting.
                    string draw = TriggeredAreaDraw;
                    if (draw != "none")
                    {
                        bool asTriggered = draw is "triggered" or "target";
                        uint? target = draw is "target" or "instant-target" ? targetId : null;
                        ushort sequence;
                        sequence = player.Connection.LockstepClient ? NextLockstepSequence(player)
                            : asTriggered ? ++player.Twister.Sequence : (ushort)0xffff;
                        await SendWorldRecord(player, player.Id, InstanceProtocol.InstantAction(player.Id, id, aim.X, aim.Y,
                            target, sequence, player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, asTriggered),
                            $"0x01ce {skill.Name} triggered by its item at ({aim.X}, {aim.Y}), drawn as {draw}{(target is { } t ? $" on 0x{t:x}" : "")}");
                    }
                    await Strike();
                    if (mana > 0 || life > 0) await SendSkillCost(player, life, $"{skill.Name} cost");
                });
                // The later hits of a row with several, each on the session's own clock and queue.
                if (area.Hits > 1)
                    
                    {
                        if (!session.Active) return;
                        long start = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player)));
                        for (int i = 1; i < area.Hits; i++)
                            session.Runtime.Schedule(start + ProjectileRuntime.Time(i * area.Every), () => session.Enqueue(async () =>
                            {
                                if (!Current()) return;
                                using var triggered = EnterTriggered(depth);
                                await Strike();
                            }));
                    }

                // One hit and its art. The client accepts the triggered action (and counts the skill's use) but shows
                // nothing for these skills from it (live 2026-11-22: 40 accepted, none seen), so the art is an effect
                // object at the spot, as a kill explosion's and a herald's are.
                async Task Strike()
                {
                    var at = aim;
                    if (area.Spread > 0)
                    {
                        var rng = AreaRng(player);
                        double angle = rng.NextDouble() * Math.Tau, far = Math.Sqrt(rng.NextDouble()) * area.Spread;
                        at = (aim.X + (int)Math.Round(Math.Cos(angle) * far), aim.Y + (int)Math.Round(Math.Sin(angle) * far));
                    }
                    // A row's scale 0 fits the art to the hit's radius (the art's own size from its file, AreaArtScale),
                    // so what is seen is what is hit; any other scale is the art's own size times it.
                    if (TriggeredAreaArt && area.Art is { } art)
                        await PresentEffectArt(player, art, at,
                            area.Scale > 0 ? area.Scale : AreaArtScale(radius ?? area.Radius ?? 12, EffectArtAo(art) ?? art), area.Seconds);
                    // from and to are the same spot, so the hit lands there whatever the skill's own targeting is.
                    await ExecuteAreaSkillHitAsync(new SkillCastContext
                    {
                        Player = player,
                        SkillId = id,
                        Gem = skill,
                        From = at,
                        To = at,
                        Immediate = true,
                        TriggeredCurrent = Current,
                        UseOverlay = new SkillUseModifiers { RadiusOverride = radius, BaseExtra = baseExtra },
                    });
                }
            })
        {
            // A "worn" rule: a pulse row goes off around the character while it moves (StartTriggeredPulse).
            Stand = (standing, grant) =>
            {
                if (EffectSkillRowOf(grant.EffectId, LeagueFor(standing.Conn))?.How == "pulse") StartTriggeredPulse(standing, grant, area);
            },
        };
        RegisterTriggeredSkillExecutor(area);
    }

    /// <summary>Base damage a granted skill states in a form the hit plan does not read: added damage per character
    /// level (<c>minimum_added_fire_damage_per_level</c>: Blazing Glare, Caustic Retribution) and spell damage per
    /// point of the worn shield's quality (Shield Shatter). Null when the skill has neither.</summary>
    static readonly (uint LevelMin, uint LevelMax, uint QualityMin, uint QualityMax)[] BaseExtraStats =
        [.. Enum.GetValues<DamageType>().OrderBy(t => (int)t).Select(t => t.ToString().ToLowerInvariant()).Select(name =>
            (Stats.Key($"minimum_added_{name}_damage_per_level") ?? 0, Stats.Key($"maximum_added_{name}_damage_per_level") ?? 0,
             Stats.Key($"spell_minimum_base_{name}_damage_per_shield_quality") ?? 0, Stats.Key($"spell_maximum_base_{name}_damage_per_shield_quality") ?? 0))];

    public static DamagePacket? TriggeredBaseExtra(Player player, SupportedGem gem)
    {
        DamagePacket? extra = null;
        int level = Math.Max(1, (int)player.Pools.Level);
        int quality = ActiveOffHand(player) is { Type.Class: "Shield" } shield ? shield.Item.Quality : 0;
        foreach (var type in Enum.GetValues<DamageType>())
        {
            var keys = BaseExtraStats[(int)type];
            double min = (double)GolemStat(gem.Stats, keys.LevelMin) * level + (double)GolemStat(gem.Stats, keys.QualityMin) * quality;
            double max = (double)GolemStat(gem.Stats, keys.LevelMax) * level + (double)GolemStat(gem.Stats, keys.QualityMax) * quality;
            if (max > 0) extra = (extra ?? DamagePacket.Empty).Add(type, new(min, max));
        }
        return extra;
    }

    /// <summary>How an item-triggered skill that hits an area is carried out and shown: the art where it goes off (a
    /// MiscAnimated Id or an .ao path; null for none), the art's size and how long it stays, a radius in place of the
    /// skill's own, and for a skill of several hits their number, the seconds between them and how far from the spot
    /// each may land.</summary>
    public sealed record TriggeredArea(string? Art = null, float Scale = 1, double Seconds = 2, int? Radius = null,
        int Hits = 1, double Every = 0, int Spread = 0);

    static EffectRules.Kind? skillKind;

    static readonly RuleTable<IReadOnlyList<GameServer.Storage.GameDataStore.EffectSkillRow>, Dictionary<string, GameServer.Storage.GameDataStore.EffectSkillRow>> EffectSkillRowCache = new();

    /// <summary>A skill's enabled row of world.db's <c>effect_skills</c>, whatever its "how", or null.</summary>
    public static GameServer.Storage.GameDataStore.EffectSkillRow? EffectSkillRowOf(string effectId) =>
        EffectSkillRowOf(effectId, null);

    internal static GameServer.Storage.GameDataStore.EffectSkillRow? EffectSkillRowOf(string effectId, LeagueRuntime? league)
    {
        var map = EffectSkillRowCache.GetValue(EffectRules.EffectSkillsFor(league), static rows =>
        {
            var dict = new Dictionary<string, GameServer.Storage.GameDataStore.EffectSkillRow>(StringComparer.Ordinal);
            foreach (var row in rows) dict[row.Effect] = row;
            return dict;
        });
        return map.GetValueOrDefault(effectId);
    }

    /// <summary>A pulse (effect_skills how "pulse": Abberath's Fury): while the rule stands and the character moves,
    /// the skill goes off around the character every "every" seconds, as the "area" executor releases it.</summary>
    static void StartTriggeredPulse(EffectRules.Standing standing, WornGrantedSkills.Grant grant, TriggeredSkillExecutor area)
    {
        var player = standing.Conn;
        double every = Math.Max(.2, EffectSkillRowOf(grant.EffectId, LeagueFor(player))?.Every ?? 1), next = 0;
        Console.WriteLine($"[gateway] {player.Connection.Remote} {grant.EffectId} is on while worn: goes off every {every:0.##} s while moving");
        EveryFrameAsPlayer(player, standing.On, p =>
        {
            double now = AreaTime(p);
            if (now < next || p.PlayerLife == 0 || InTown(p) || InGracePeriod(p) || !p.Walk.Moving(now)) return Task.CompletedTask;
            next = now + every;
            var here = p.Walk.Position(now);
            area.Run(new EffectRules.Fire(p, new ChargeEvent.SkillUse(false, false, false) { Effect = grant.Effect, At = here }, now, skillKind!, [], ["self"], null)
                { Source = standing.Source }, grant);
            return Task.CompletedTask;
        });
    }

    sealed record TriggeredAreaTable(IReadOnlyList<GameServer.Storage.GameDataStore.EffectSkillRow> Rows, int AddedVersion, Dictionary<string, TriggeredArea> Skills);
    static readonly object TrackedDamageAuraGate = new();
    static readonly List<(TrackedDamageAura Entry, Action Cleanup)> TrackedDamageAuras = [];

    sealed class TrackedDamageAura(Player owner, GameArea area, ushort ownRow, string effectId)
    {
        public readonly WeakReference<Player> Owner = new(owner);
        public readonly GameArea Area = area;
        public readonly ushort OwnRow = ownRow;
        public readonly string EffectId = effectId;
        public uint RingId;
        public bool Shown;
    }

    static void PruneTrackedAurasLocked()
    {
        for (int i = TrackedDamageAuras.Count - 1; i >= 0; i--)
            if (!TrackedDamageAuras[i].Entry.Owner.TryGetTarget(out _))
                TrackedDamageAuras.RemoveAt(i);
    }

    static void UntrackDamageAura(TrackedDamageAura entry)
    {
        lock (TrackedDamageAuraGate)
            for (int i = TrackedDamageAuras.Count - 1; i >= 0; i--)
                if (ReferenceEquals(TrackedDamageAuras[i].Entry, entry)) TrackedDamageAuras.RemoveAt(i);
    }

    static void PurgeAuraRing(Player player, GameArea area, uint ringId, string effectId)
    {
        string log = $"0x02bd {effectId}'s circle 0x{ringId:x} leaves";
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
        {
            _ = SendWorldRemoval(player, ringId, log);
            return;
        }
        area.Objects.RetireOwned(ringId, player, log);
    }

    internal static void ClearGrantedSkillAuras(Player player)
    {
        List<Action>? cleanups = null;
        lock (TrackedDamageAuraGate)
        {
            for (int i = TrackedDamageAuras.Count - 1; i >= 0; i--)
            {
                var (entry, cleanup) = TrackedDamageAuras[i];
                if (!entry.Owner.TryGetTarget(out var target) || ReferenceEquals(target, player))
                {
                    if (target is not null) (cleanups ??= []).Add(cleanup);
                    TrackedDamageAuras.RemoveAt(i);
                }
            }
        }
        if (cleanups is null) return;
        foreach (var cleanup in cleanups) cleanup();
    }

    internal static IDisposable CleanupGrantedSkillAurasOnUnload() => new GrantedSkillAuraCleanup();

    sealed class GrantedSkillAuraCleanup : IDisposable
    {
        public void Dispose()
        {
            (TrackedDamageAura Entry, Action Cleanup)[] items;
            lock (TrackedDamageAuraGate)
            {
                items = [.. TrackedDamageAuras];
                TrackedDamageAuras.Clear();
            }
            foreach (var (entry, cleanup) in items)
            {
                if (!entry.Owner.TryGetTarget(out _)) continue;
                if (entry.Area.Owned || !entry.Area.Driven) cleanup();
                else entry.Area.Defer(_ => cleanup());
            }
        }
    }

    static readonly RuleTable<IReadOnlyList<GameServer.Storage.GameDataStore.EffectSkillRow>, TriggeredAreaTable> TriggeredAreaCache = new();
    static Dictionary<string, TriggeredArea> addedTriggeredAreas = [];
    static int _addedTriggeredAreaVersion;

    /// <summary>A row of <c>effect_buffs</c> ready to use: the buff's BuffDefinitions row and its stats, each a fixed
    /// value or read from one of the skill's own stats.</summary>
    public sealed record TriggeredBuff(string? Buff, ushort Row, string? Routine, double? Seconds,
        (uint Key, int Value, uint? From)[] Stats);

    static readonly RuleTable<IReadOnlyList<GameServer.Storage.GameDataStore.EffectBuffRow>, Dictionary<string, TriggeredBuff>> TriggeredBuffCache = new();
    static readonly Dictionary<string, Func<Player, ushort, Task>> buffRoutines = new(StringComparer.Ordinal);

    /// <summary>Names a skill's own buff routine for <c>effect_buffs.routine</c>: it is given the player and the
    /// granted skill's id, and reads the skill's numbers from that skill.</summary>
    public static IDisposable RegisterBuffRoutine(string name, Func<Player, ushort, Task> routine)
    {
        lock (TriggeredSkillGate) buffRoutines[name] = routine;
        return new TriggeredSkillHandle(() =>
        {
            lock (TriggeredSkillGate)
                if (buffRoutines.TryGetValue(name, out var existing) && ReferenceEquals(existing, routine))
                    buffRoutines.Remove(name);
        });
    }

    /// <summary>The buff the "buff" executor gives for a released skill (world.db's <c>effect_buffs</c>), or null. A row
    /// that names an unknown buff or stat is left out and logged.</summary>
    public static TriggeredBuff? TriggeredBuffOf(string effectId) =>
        TriggeredBuffOf(effectId, null);

    internal static TriggeredBuff? TriggeredBuffOf(string effectId, LeagueRuntime? league)
    {
        var map = TriggeredBuffCache.GetValue(EffectRules.EffectBuffsFor(league), static rows =>
        {
            var buffs = new Dictionary<string, TriggeredBuff>(StringComparer.Ordinal);
            foreach (var row in rows)
                try
                {
                    ushort buffRow = 0;
                    if (row.Buff is { } buff)
                    {
                        int found = -1;
                        foreach (var definition in ClientTables.Table("BuffDefinitions"))
                            if (definition.Text("Id") == buff) { found = definition.Index; break; }
                        if (found < 0) throw new FormatException($"unknown buff \"{buff}\"");
                        buffRow = (ushort)found;
                    }
                    List<(uint, int, uint?)> stats = [];
                    using var json = JsonDocument.Parse(row.Stats);
                    foreach (var stat in json.RootElement.EnumerateObject())
                    {
                        uint key = Program.Stats.Key(stat.Name) ?? throw new FormatException($"unknown stat \"{stat.Name}\"");
                        if (stat.Value.ValueKind == JsonValueKind.String)
                            stats.Add((key, 0, Program.Stats.Key(stat.Value.GetString() ?? "")
                                ?? throw new FormatException($"unknown stat \"{stat.Value.GetString()}\"")));
                        else stats.Add((key, stat.Value.GetInt32(), null));
                    }
                    buffs[row.Effect] = new(row.Buff, buffRow, row.Routine, row.Seconds, [.. stats]);
                }
                catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException)
                {
                    Console.WriteLine($"[gateway] effect_buffs row \"{row.Effect}\" is left out: {e.Message}");
                }
            return buffs;
        });
        return map.GetValueOrDefault(effectId);
    }

    /// <summary>A skill the "ground" executor carries out: its effect_skills row with how "ground", whose art names
    /// the ground's kind (ConsecratedGround, ShockedGround, ChilledGround, SmokeCloud).</summary>
    public static (FlaskGrounds.Kind Kind, GameServer.Storage.GameDataStore.EffectSkillRow Row)? TriggeredGroundOf(string effectId) =>
        TriggeredGroundOf(effectId, null);

    internal static (FlaskGrounds.Kind Kind, GameServer.Storage.GameDataStore.EffectSkillRow Row)? TriggeredGroundOf(string effectId, LeagueRuntime? league) =>
        EffectSkillRowOf(effectId, league) is { How: "ground", Art: { } art } row && Enum.TryParse<FlaskGrounds.Kind>(art, out var kind)
            && kind != FlaskGrounds.Kind.Taunt ? (kind, row) : null;

    /// <summary>The skills the "area" executor releases: world.db's <c>effect_skills</c> rows with how "area" (the
    /// art of most is a best guess until its row is checked against the game), and those a module or mod added
    /// with <see cref="AllowTriggeredAreaSkill"/>. A row wins over an added one: the table is the user's.</summary>
    public static TriggeredArea? TriggeredAreaOf(string effectId) =>
        TriggeredAreaOf(effectId, null);

    internal static TriggeredArea? TriggeredAreaOf(string effectId, LeagueRuntime? league)
    {
        var rows = EffectRules.EffectSkillsFor(league);
        int addedVersion = Volatile.Read(ref _addedTriggeredAreaVersion);
        var table = TriggeredAreaCache.GetValue(rows, static r => new(r, -1, []));
        if (table.AddedVersion != addedVersion)
            lock (TriggeredSkillGate)
            {
                addedVersion = Volatile.Read(ref _addedTriggeredAreaVersion);
                table = TriggeredAreaCache.GetValue(rows, static r => new(r, -1, []));
                if (table.AddedVersion != addedVersion)
                {
                    var skills = new Dictionary<string, TriggeredArea>(addedTriggeredAreas, StringComparer.Ordinal);
                    foreach (var row in rows)
                        if (row.How == "area")
                            skills[row.Effect] = new(row.Art, (float)row.Scale, row.Seconds, row.Radius, row.Hits, row.Every, row.Spread);
                        // A pulse is one area hit each time: its "every" is the time between pulses, not a storm's.
                        else if (row.How == "pulse")
                            skills[row.Effect] = new(row.Art, (float)row.Scale, row.Seconds, row.Radius, 1, 0, 0);
                    table = new(rows, addedVersion, skills);
                    TriggeredAreaCache.AddOrUpdate(rows, table);
                }
            }
        return table.Skills.GetValueOrDefault(effectId);
    }

    /// <summary>Whether the "area" executor shows its art (the effect object). A switch for testing.</summary>
    public static volatile bool TriggeredAreaArt = true;

    /// <summary>How the client is told of an item-triggered area spell: "triggered" (the triggered form of the server's
    /// action, 0x1ce with its trigger bit), "instant" (the plain form, as a server-run gem use), "target" or
    /// "instant-target" (the same with the monster as the action's target), or "none".</summary>
    public static volatile string TriggeredAreaDraw = "triggered";

    public static IDisposable AllowTriggeredAreaSkill(string effectId, string? art = null) =>
        AllowTriggeredAreaSkill(effectId, new TriggeredArea(art));

    public static IDisposable AllowTriggeredAreaSkill(string effectId, TriggeredArea area)
    {
        lock (TriggeredSkillGate)
        {
            addedTriggeredAreas = new(addedTriggeredAreas) { [effectId] = area };
            Interlocked.Increment(ref _addedTriggeredAreaVersion);
        }
        return new TriggeredSkillHandle(() =>
        {
            lock (TriggeredSkillGate)
                if (addedTriggeredAreas.TryGetValue(effectId, out var existing) && ReferenceEquals(existing, area))
                {
                    var next = new Dictionary<string, TriggeredArea>(addedTriggeredAreas, StringComparer.Ordinal);
                    next.Remove(effectId);
                    addedTriggeredAreas = next;
                    Interlocked.Increment(ref _addedTriggeredAreaVersion);
                }
        });
    }

    static readonly RuleTable<IReadOnlyList<ClientRow>, Dictionary<string, string>> MiscAnimatedAoCache = new();

    static Dictionary<string, string> MiscAnimatedAoMap() =>
        MiscAnimatedAoCache.GetValue(ClientTables.Table("MiscAnimated"), static rows =>
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
                if (row.Text("Id") is { Length: > 0 } id && row.Text("AOFile") is { Length: > 0 } ao)
                    dict.TryAdd(id, ao);
            return dict;
        });

    /// <summary>Eagerly builds the <c>MiscAnimated</c> .ao lookup map from <c>ClientTables</c> inside <c>LoadData</c>.</summary>
    internal static void LoadEffectArtData()
    {
        if (ClientTables.Has("MiscAnimated")) _ = MiscAnimatedAoMap();
    }

    /// <summary>The .ao file of one of the client's MiscAnimated effects by its Id, or the text itself when it already
    /// is a path; null when the client has no such effect.</summary>
    public static string? EffectArtAo(string art)
    {
        if (art.EndsWith(".ao", StringComparison.OrdinalIgnoreCase)) return art;
        if (!ClientTables.Has("MiscAnimated")) return null;
        return MiscAnimatedAoMap().GetValueOrDefault(art);
    }

    /// <summary>The Ids of the client's MiscAnimated effects that contain this text: for a tool that lets a person pick one.</summary>
    public static IReadOnlyList<string> EffectArtIds(string part, int most = 20)
    {
        if (!ClientTables.Has("MiscAnimated")) return [];
        var found = new List<string>();
        foreach (var row in ClientTables.Table("MiscAnimated"))
            if (row.Text("Id") is { } id && id.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(id);
                if (found.Count >= most) break;
            }
        return found;
    }

    /// <summary>Shows one of the client's effects at a spot for a while, as an effect object: a MiscAnimated Id or an
    /// .ao path. Removed by the projectile session's own scheduler, so nothing is left running for it.</summary>
    public static async Task<bool> PresentEffectArt(Player player, string art, (int X, int Y) at, float scale = 1, double seconds = 2)
    {
        if (EffectArtAo(art) is not { } ao) return false;
        var session = ProjectilesFor(player);
        var effect = new EffectObject(at.X, at.Y, ao) { Scale = scale };
        return await session.ShowTemporaryEffect(effect, $"0x02bb effect {art} at ({at.X}, {at.Y})", seconds);
    }

    public sealed partial class ProjectileSession
    {
        internal async Task<bool> ShowTemporaryEffect(EffectObject effect, string log, double seconds)
        {
            if (!Active || Player.LeavingArea) return false;
            uint id = Player.TakeObjectId();
            if (Player.RegisterProjectileObject(id) is not { } registration) return false;
            // Retirement also owns the registration while a lockstep birth waits for its first frame.
            lock (pendingEffects) pendingEffects.Add(registration);
            bool created = false;
            try
            {
                created = await SendWorldCreate(Player, id,
                    () => Active && ReferenceEquals(Player.ProjectileRegistrationFor(id), registration)
                        ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob())
                        : null, log, wake: true);
            }
            finally
            {
                lock (pendingEffects) pendingEffects.Remove(registration);
                if (!created) RetireSkillEffectObject(id, registration);
            }
            if (!created) return false;
            long until = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))) + ProjectileRuntime.Time(seconds);
            RemoveTrackedObject(id, registration, delay: until - Runtime.Now);
            return true;
        }
    }

    static bool StillWornActive(Player player, WornGrantedSkills.Grant grant) =>
        WornGrantedSkillOwner(player).StillWorn(grant, ItemsOf(player).EquipmentSnapshot(),
            ActiveItemFilter(InactiveItems.GetValueOrDefault(CharacterName(player))));
}
