using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadPassiveGrantedSkillsRulesData()
    {
        GrantedSkills = NewGrantedSkills(false);
        RegisterPassiveSkillHooks();
    }

    static readonly object PassiveSkillHooksLock = new();
    static List<IDisposable>? PassiveSkillHookSubscriptions;

    /// <summary>
    /// Registers the GameEvents hooks for passive-granted ascendancy skills (Primal Aegis, Sentinel of Radiance,
    /// Triggerbots, Barkskin + Lesson of the Seasons, Unbound Avatar, Tawhoa's Chosen, and passive Raise Spiders)
    /// under owner <c>"Game"</c> so module unload releases them automatically and reloads are idempotent.
    /// </summary>
    static void RegisterPassiveSkillHooks()
    {
        lock (PassiveSkillHooksLock)
        {
            if (PassiveSkillHookSubscriptions is not null)
                foreach (var sub in PassiveSkillHookSubscriptions) sub.Dispose();
            const string owner = "Game";
            PassiveSkillHookSubscriptions =
            [
                GameEvents.SkillCastAt.Add(owner, HandlePassiveGrantedSkillCastAt),
                GameEvents.CompanionTick.Add(owner, TickPassiveGrantedSkills),
                GameEvents.PlayerStatSources.Add(owner, WithPassiveGrantedSkillStats),
                GameEvents.OutgoingDamage.Add(owner, UnboundAvatarOutgoingDamage),
                GameEvents.OutgoingDamage.Add(owner, RavenousOutgoingDamage),
                GameEvents.PlayerEntered.Add(owner, OnPassiveSkillsPlayerEntered),
                GameEvents.PlayerStatsChanged.Add(owner, OnPassiveSkillsPlayerStatsChanged),
                GameEvents.PlayerLeaving.Add(owner, OnPassiveSkillsPlayerLeaving),
                GameEvents.TransientClosing.Add(owner, ClearPassiveGrantedSkillStates),
                GameEvents.Kill.Add(owner, PassiveRaiseSpidersOnKill),
            ];
        }
    }

    static bool? HandlePassiveGrantedSkillCastAt(Player player, string? effectId, ushort skillId,
        (int X, int Y) to, Func<bool> current) =>
        HandleCastBarkskin(player, effectId, skillId, to, current)
        ?? HandleCastAilmentBearer(player, effectId, skillId);

    public static Dictionary<uint, int> WithPassiveGrantedSkillStats(Player player, Dictionary<uint, int> stats)
    {
        stats = WithTriggerbotsStats(player, stats);
        stats = WithBarkskinStats(player, stats);
        stats = WithUnboundAvatarStats(player, stats);
        stats = WithElementalAdaptationStats(player, stats);
        return WithShadeFormStats(player, WithRavenousStats(player, stats));
    }

    static bool NeedsPassiveGrantedSkillLockTick(Player player) =>
        HasPrimalAegisTickWork(player)
        || LivingSentinelOfRadiance(player) is not null
        || SentinelBurningFields.TryGetValue(player, out _)
        || DarkEffigies.TryGetValue(player, out _)
        || (BarkskinStates.TryGetValue(player, out var bark) && (bark.Active || bark.PresentedActive))
        || (UnboundAvatarStates.TryGetValue(player, out var unbound)
            && (unbound.HasGrant || unbound.UnboundActive || unbound.Charges > 0
                || unbound.PresentedUnbound || unbound.PresentedCharges > 0));

    static async Task TickPassiveGrantedSkills(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
        bool statsChanged = false;
        bool unboundChanged = false;
        if (NeedsPassiveGrantedSkillLockTick(player))
        {
            using (ProjectileMutation(player, advance: false))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
                TickPrimalAegisLocked(player, now);
                TickSentinelBurningAuraLocked(player, now);
                TickDarkEffigyLocked(player, now);
                statsChanged |= TickBarkskinLocked(player, now);
                unboundChanged = TickUnboundAvatarLocked(player, now);
            }
        }
        await TickTriggerbots(player, now);
        await TickBoneFeeders(player, now);
        await TickTawhoasChosen(player, now);
        if ((statsChanged || unboundChanged) && !player.Closed && !player.LeavingArea)
        {
            await SendCharacterStats(player, PlayerStatChange.Sources);
            if (unboundChanged) await SendNativeCooldownRefresh(player);
        }
    }

    static async Task OnPassiveSkillsPlayerEntered(Player player)
    {
        double now = AreaTime(player);
        TickPrimalAegisLocked(player, now);
        await TickTriggerbots(player, now);
        await TickBoneFeeders(player, now);
    }

    static async Task OnPassiveSkillsPlayerStatsChanged(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        if (RavenousBuffOf.TryGetValue(player, out _))
            using (ProjectileMutation(player, advance: false)) ReconcileRavenousLocked(player);
        double now = AreaTime(player);
        TickPrimalAegisLocked(player, now);
        await TickTriggerbots(player, now);
        await TickBoneFeeders(player, now);
    }

    static Task OnPassiveSkillsPlayerLeaving(Player player, string _)
    {
        ClearPassiveGrantedSkillStates(player);
        return Task.CompletedTask;
    }

    static void ClearPassiveGrantedSkillStates(Player player)
    {
        ClearPrimalAegis(player);
        ClearSentinelBurningAuraLocked(player);
        ClearTriggerbots(player);
        ClearBoneFeeders(player);
        ClearDarkEffigyForLeaving(player);
        ClearRavenousLocked(player);
        ClearWardenAscendancySkills(player);
        ClearTawhoasChosen(player);
    }

    // A grant can also come from an anoint or a pair of jewels. Use the same qualified sources as the
    // skill bar and retain the granting node through corpse selection and both releases of a pair.
    sealed class SpiderSource
    {
        public bool Available;
    }
    static readonly RuleTable<StatSourcesResult, SpiderSource> SpiderSources = new();

    static bool HasPassiveRaiseSpidersGrant(Player player)
    {
        var sources = player.StatSourcesCache;
        if (sources is not null && SpiderSources.TryGetValue(sources, out var found)) return found.Available;
        bool available = PlayerSkillSourcesLocked(player).Any(s => s.Active && s.PassiveGrant?.EffectId == ItemSpider.Id);
        if (sources is not null) SpiderSources.AddOrUpdate(sources, new() { Available = available });
        return available;
    }

    static void PassiveRaiseSpidersOnKill(KillContext kill)
    {
        var player = kill.Player;
        if (!kill.PlayerKill || !kill.Monster.Hostile || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || InTown(player) || !HasPassiveRaiseSpidersGrant(player)) return;
        double now = AreaTime(player);
        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!source.Active || source.PassiveGrant is not { } grant || grant.EffectId != ItemSpider.Id) continue;
            var gem = SupportedSkill(player, source.Id);
            if (!gem.RequirementsMet || !RandomRolls.Chance(GolemStat(gem.Stats, Stat.ChanceToCastOnKillPctTargetSelf),
                100, AreaRng(player))) continue;
            var trigger = new ItemMinionTrigger(source.Id, default, ItemSpider, player.Walk.Position(now),
                player.ProjectileEpoch, CombatLifetime, grant);
            kill.Later(() => FireItemMinionTrigger(player, trigger, now));
        }
    }

    static PassiveGrantedSkills GrantedSkills = default!;
    static PassiveGrantedSkills RuthlessGrantedSkills = default!;
    static PassiveGrantedSkills NewGrantedSkills(bool ruthless) => new(ruthless ? HardModeSkills : Skills, ruthless: ruthless);

    public static IReadOnlyList<PassiveGrantedSkills.Grant> PassiveSkillGrants(Player player, IEnumerable<ushort> nodes) =>
        (LeagueFor(player).HardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes);

    sealed class TimelessReplacedMemo
    {
        public long Mutations = -1;
        public ModCatalog? Mods;
        public List<(int Slot, TimelessSpec Spec)>? Timeless;
        public PassiveTree? Tree;
        public AscendancyIdentity? Selection;
        public int PassivesCount = -1, AscendancyCount = -1, DescendancyCount = -1, NodesHash;
        public HashSet<ushort> Replaced = [];
        public int ReplacedHash;
    }

    static readonly RuleTable<PlayerInventories, TimelessReplacedMemo> TimelessReplacedByInventory = new();
    static readonly HashSet<ushort> EmptyReplacedNodes = [];

    static (HashSet<ushort> Replaced, int Hash) TimelessReplacedState(Player player)
    {
        var items = ItemsOf(player);
        var mods = ItemsFor(player).Mods;
        var memo = TimelessReplacedByInventory.GetOrCreateValue(items);
        long mutations = items.Mutations;
        List<(int Slot, TimelessSpec Spec)>? timeless;
        PassiveTree tree;
        var c = player.Character;
        var passives = c.Passives;
        var ascendancy = c.MainAscendancy.Allocated;
        var descendancy = c.DescendancyNodes;
        var selection = c.MainAscendancy.Selection;
        int nodesHash;
        lock (memo)
        {
            if (memo.Mutations == mutations && memo.Mods == mods)
                timeless = memo.Timeless;
            else
            {
                timeless = null;
                foreach (var jewel in items.Items(PlayerInventories.PassiveJewels).Where(i => !Passives.IsAtlasJewelSlot(i.X)).OrderBy(i => i.X))
                    if (jewel.Item.Identified && TimelessJewelCatalog.Read(jewel.Item, mods) is { } spec)
                        (timeless ??= []).Add((jewel.X, spec));
                memo.Timeless = timeless;
                memo.Mutations = mutations;
                memo.Mods = mods;
                memo.PassivesCount = -1;
            }
            if (timeless is null) return (EmptyReplacedNodes, 0);
            tree = PassivesFor(player);
            nodesHash = PassiveNodesHash(passives, ascendancy);
            foreach (ushort node in descendancy) nodesHash ^= HashCode.Combine(3, node);
            if (memo.Tree == tree && memo.Selection == selection && memo.PassivesCount == passives.Count
                && memo.AscendancyCount == ascendancy.Count && memo.DescendancyCount == descendancy.Count
                && memo.NodesHash == nodesHash)
                return (memo.Replaced, memo.ReplacedHash);
        }

        HashSet<ushort> replaced = EmptyReplacedNodes;
        int replacedHash = 0;
        if (!SuppressOrdinaryJewels(player, tree, selection))
        {
            foreach (var (slot, spec) in timeless)
            {
                if (tree.JewelNodeForSlot(slot) is not { } socket || !passives.Contains(socket)) continue;
                HashSet<ushort> allocated = [.. passives, .. ascendancy];
                var selectedDef = selection is { } choice ? Ascendancies.Find(choice) : null;
                int baseClass = SkillsFor(player).ClassFor(c.ClassRow).IntegerId;
                var affected = TimelessJewels.Affected(tree, socket, spec, allocated, baseClass, selectedDef);
                HashSet<ushort>? foundReplaced = null;
                foreach (ushort node in allocated)
                    if (affected.Contains(node) && tree.Find(node) is { } passive
                        && TimelessJewels.Alternate(passive, spec, node) is { Replaces: true })
                    {
                        (foundReplaced ??= []).Add(node);
                        replacedHash = unchecked(replacedHash * 31 + node);
                    }
                if (foundReplaced is not null) replaced = foundReplaced;
                break;
            }
        }
        lock (memo)
        {
            if (memo.Mutations == mutations && memo.Mods == mods)
            {
                memo.Tree = tree;
                memo.Selection = selection;
                memo.PassivesCount = passives.Count;
                memo.AscendancyCount = ascendancy.Count;
                memo.DescendancyCount = descendancy.Count;
                memo.NodesHash = nodesHash;
                memo.Replaced = replaced;
                memo.ReplacedHash = replacedHash;
            }
        }
        return (replaced, replacedHash);
    }

    static HashSet<ushort> TimelessReplacedNodes(Player player) => TimelessReplacedState(player).Replaced;

    public static int TimelessReplacedHash(Player player) => TimelessReplacedState(player).Hash;

    public static ushort[] EffectivePassiveGrantNodes(Player player, bool includeJewelNodes = false, bool includeAnoints = false)
    {
        var c = player.Character;
        var replaced = TimelessReplacedNodes(player);
        var list = new List<ushort>(c.Passives.Count + c.MainAscendancy.Allocated.Count + 4);
        for (int i = 0; i < c.Passives.Count; i++)
            if (!replaced.Contains(c.Passives[i])) list.Add(c.Passives[i]);
        for (int i = 0; i < c.MainAscendancy.Allocated.Count; i++)
            if (!replaced.Contains(c.MainAscendancy.Allocated[i])) list.Add(c.MainAscendancy.Allocated[i]);
        if (includeJewelNodes)
            foreach (ushort n in JewelAllocatedNodes(player))
                if (!replaced.Contains(n)) list.Add(n);
        if (includeAnoints)
            foreach (ushort n in AnointPassives.GrantedFor(player))
                if (!replaced.Contains(n)) list.Add(n);
        foreach (ushort n in ForbiddenPassives.GrantedArrayFor(player))
            if (!replaced.Contains(n)) list.Add(n);
        return [.. list];
    }

    /// <summary>The skills the player's allocated passives grant whose node carries this trigger stat
    /// (<c>has_trigger_on_crit_by_unique_enemy</c> and the like; the level row's AdditionalFlags name the same trigger).
    /// A tattoo that replaces such a node (the Loyalty summons) is a grant of its own: its
    /// PassiveSkillOverrides.Effect and the has_trigger_on_* stat from TattooStats. Call in the area's frame.</summary>
    static IEnumerable<PassiveGrantedSkills.Grant> TriggeredGrantsLocked(Player player, uint key)
    {
        var passives = PassivesFor(player);
        var passiveGrants = (LeagueFor(player).HardMode ? RuthlessGrantedSkills : GrantedSkills)
            .For(EffectivePassiveGrantNodes(player, includeJewelNodes: true, includeAnoints: true))
            .Where(g => passives.Find(g.Node)?.Stats.Any(s => s.Key == key && s.Value != 0) == true);
        return passiveGrants.Concat(TattooTriggeredGrantsLocked(player, key));
    }

    // Tattooed passives whose effect is a granted triggered skill: the tattoo's trigger stat comes from its
    // TattooStats row and the skill from the client's PassiveSkillOverrides.Effect (a GrantedEffectsPerLevel row).
    internal static IEnumerable<PassiveGrantedSkills.Grant> TattooTriggeredGrantsLocked(Player player, uint triggerKey)
    {
        var skills = SkillsFor(player);
        Dictionary<ushort, string> tattoos = new(player.Character.Tattoos);
        if (tattoos.Count == 0) yield break;
        HashSet<ushort> allocatedNodes = [.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated];
        var replaced = TimelessReplacedNodes(player);
        foreach (var (node, name) in tattoos)
        {
            if (!allocatedNodes.Contains(node) || replaced.Contains(node)) continue;
            if (TattooCatalogue.Find(name) is not { GrantsSkill: true } entry) continue;
            if (TattooStats.For(name)?.Any(s => s.Key == triggerKey && s.Value != 0) != true) continue;
            if (skills.EffectsPerLevel(entry.Effect) is not { } level || skills.EffectId(level.Effect) is not { } effectId) continue;
            yield return new(node, entry.Effect, level.Effect, effectId, level.Level);
        }
    }

    // The skills the player's allocated passives grant, as virtual gem sources after the socketed gems
    // (GemSkillEffectsAt, SupportedSkillAt): same id rules, the granted level, quality 0, no supports.
    // Only skills with an executor join the skill list (the client would otherwise offer a skill that does nothing).
    static IReadOnlyList<PassiveGrantedSkills.Grant> GrantedSkillsOf(Player player)
    {
        ushort[] nodes = EffectivePassiveGrantNodes(player, includeJewelNodes: true, includeAnoints: true);
        var catalog = LeagueFor(player).HardMode ? RuthlessGrantedSkills : GrantedSkills;
        List<PassiveGrantedSkills.Grant> grants = [.. catalog.For(nodes)
            .Where(g => AuraCatalog.Supported(g.EffectId) || IsRelicSkill(g.EffectId) || IsPassiveSpectralCompanion(g.EffectId)
                || IsPassiveGrantedActiveSkill(g.EffectId) || g.EffectId is "SummonHarbingerOfDirectionsUber" or TriggeredMoltenStrikeEffect
                    or ShadeFormWhenHitEffect
                || CurseCatalog.All.ContainsKey(g.EffectId)
                || GameEvents.GrantedSkillExecutable.For(player).Any(accept => accept(player, g.EffectId)))];
        // A descendancy skill the main list already grants stays one skill: a Warden's Mother's Teachings and Wildwood
        // Blessing both grant Barkskin.
        var descendancy = catalog.For(player.Character.DescendancyNodes)
            .Where(g => g.EffectId is MistyReflectionEffect or WardShatterEffect or MadnessEffect or PenanceMarkEffect
                or PacifyEffect or DarkEffigyEffect or AfflictionEffect or RavenousEffect or BrineTorrentEffect
                or BarkskinEffect
                || IsPassiveSpectralCompanion(g.EffectId));
        foreach (var g in descendancy)
            if (!grants.Exists(main => main.Effect == g.Effect)) grants.Add(g);
        if (BuiltInDetonateMines(player) is { } detonate) grants.Add(detonate);
        return grants;
    }

    // The built-in Detonate Mines (GrantedEffects DetonateMines, the skill bar's D slot), apart from the gem's
    // GemDetonateMines: live 3.30 offers it to a player with a mine skill and no Detonate Mines gem. Character.ot has no
    // such basic_action, so the client needs it in the skill list. It joins the granted skills on a synthetic node (above
    // every PassiveSkillGraphId, 65528 in 3.29) so its id stays stable, and runs the gem's detonation path
    // (IsMineDetonation already names DetonateMines).
    const ushort BuiltInDetonateMinesNode = 0xFFFF;
    const string BuiltInDetonateMinesEffect = "DetonateMines";
    const int MineSkillType = 35;

    static PassiveGrantedSkills.Grant? BuiltInDetonateMines(Player player)
    {
        if (!ThrowsMines(player)) return null;
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(BuiltInDetonateMinesEffect);
        if (effect < 0 || skills.Find(0, BuiltInDetonateMinesEffect, 1) is not { } level) return null;
        return new(BuiltInDetonateMinesNode, (int)level.EffectsPerLevelRow, effect, BuiltInDetonateMinesEffect, 1);
    }

    /// <summary>An active socketed gem or worn-item skill/support throws mines: a mine active skill, or a support that
    /// makes its skill a mine.</summary>
    static bool ThrowsMines(Player player)
    {
        var items = ItemsFor(player);
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        foreach (var place in GemRequirementSnapshot.PlacesIn(equipment))
            if (inactive?.Contains(place.ItemId) != true)
                foreach (int effect in items.GemEffects(place.Gem))
                    if (IsMineGrantEffect(effect)) return true;
        foreach (var grant in AllWornGrantedSkillsOf(player, equipment))
            if (inactive?.Contains(grant.Host) != true && IsMineGrantEffect(grant.Effect)) return true;
        var mods = items.Mods;
        foreach (var (row, worn) in equipment)
        {
            if (inactive?.Contains(worn.Id) == true) continue;
            foreach (var itemMod in ItemModStats.AllMods(worn.Item))
            {
                if (mods.ByHash(itemMod.Hash) is not { } mod) continue;
                int count = Math.Min(mod.Stats.Count, itemMod.Values.Count);
                for (int i = 0; i < count; i++)
                {
                    uint statId = mod.Stats[i].Id;
                    if (statId is Stat.LocalRandomSupportGemIndex or Stat.LocalRandomSupportGemIndex1)
                    {
                        uint levelStat = statId == Stat.LocalRandomSupportGemIndex
                            ? Stat.LocalRandomSupportGemLevel : Stat.LocalRandomSupportGemLevel1;
                        if (ItemModStats.LocalValue(worn.Item, mods, levelStat) > 0
                            && Supports.RandomSupportEffect(itemMod.Values[i]) is int effect
                            && IsMineGrantEffect(effect))
                            return true;
                    }
                    else if (row is PlayerInventories.Ring1 or PlayerInventories.Ring2
                        && statId is Stat.LocalPearlRandomSupportGem1Index or Stat.LocalPearlRandomSupportGem2Index)
                    {
                        uint levelStat = statId == Stat.LocalPearlRandomSupportGem1Index
                            ? Stat.LocalPearlRandomSupportGem1Level : Stat.LocalPearlRandomSupportGem2Level;
                        if (ItemModStats.LocalValue(worn.Item, mods, levelStat) > 0)
                            foreach (int effect in Supports.NonActiveSupportEffects(itemMod.Values[i]))
                                if (IsMineGrantEffect(effect)) return true;
                    }
                }
            }
        }
        return false;
    }

    static bool IsMineGrantEffect(int effect) =>
        Supports.Of(effect) is { } gem && (gem.Support ? gem.Added : gem.Types).Contains(MineSkillType);

    static bool IsPassiveGrantedActiveSkill(string effectId) =>
        IsSentinelOfRadianceSkill(effectId)
        || effectId is BarkskinEffect or AilmentBearerEffect or "RaiseSpiders";

    // A granted triggered skill (InbuiltTrigger) has no bar use: it runs from its trigger and stays out of the skill list.
    // Summon Elemental Relic (GEPL 78412 at level 20: Paladin's Elemental Valiance and the Guardian's Unwavering Crusade,
    // the same buff and grant) is the one with an executor (PlayerMinions.cs).
    static bool IsRelicSkill(string effectId) => effectId is "SummonElementalRelic" or "SummonElementalRelicHardMode";

    sealed class RelicTriggerCache
    {
        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int NodeHash;
        public bool HardMode;
        public (PassiveGrantedSkills.Grant Grant, int AllyRadius)? Result;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, RelicTriggerCache> RelicTriggerCaches = new();

    /// <summary>The relic skill the player's passives grant and the radius of the buff (BuffTemplates 546, the player
    /// and his allies within 60 cells) whose can_trigger_summon_elemental_relic_on_nearby_ally_kill_or_on_hit_rare_or_unique
    /// lets their kills and hits trigger it; null without both.</summary>
    static (PassiveGrantedSkills.Grant Grant, int AllyRadius)? RelicTriggerOf(Player player)
    {
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        var jewelNodes = JewelAllocatedNodes(player);
        ushort forbidden = ForbiddenPassives.GrantedFor(player) ?? 0;
        if (passives.Count == 0 && ascendancy.Count == 0 && jewelNodes.Count == 0 && forbidden == 0) return null;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = 17;
        foreach (ushort n in passives) hash = unchecked(hash * 31 + n);
        foreach (ushort n in ascendancy) hash = unchecked(hash * 31 + n);
        foreach (ushort n in jewelNodes) hash = unchecked(hash * 31 + n);
        hash = unchecked(hash * 31 + forbidden);
        hash = unchecked(hash * 31 + TimelessReplacedHash(player));
        var cache = RelicTriggerCaches.GetOrCreateValue(player);
        if (cache.PassivesCount == passives.Count && cache.AscendancyCount == ascendancy.Count
            && cache.NodeHash == hash && cache.HardMode == hardMode)
            return cache.Result;
        ushort[] nodes = EffectivePassiveGrantNodes(player, includeJewelNodes: true);
        uint? enables = Stat.CanTriggerSummonElementalRelicOnNearbyAllyKillOrOnHitRareOrUnique;
        (PassiveGrantedSkills.Grant Grant, int AllyRadius)? result = null;
        if (PassiveBuffAuras.AllyAurasFor(nodes, hardMode).FirstOrDefault(a => a.Stats.Any(s => s.Key == enables && s.Value != 0))
            is { } buff)
        {
            var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes).FirstOrDefault(g => IsRelicSkill(g.EffectId));
            if (grant.Node != 0) result = (grant, buff.Radius);
        }
        cache.PassivesCount = passives.Count;
        cache.AscendancyCount = ascendancy.Count;
        cache.NodeHash = hash;
        cache.HardMode = hardMode;
        cache.Result = result;
        return result;
    }

    /// <summary>
    /// A hit or kill that may trigger Summon Elemental Relic, in the area's frame: a kill, and a hit with damage on a
    /// rare or unique monster, each roll the skill's skill_triggered_by_nearby_allies_kill_or_hit_rare_unique_%_chance (25)
    /// once, by the player, a nearby ally, or a living minion at <paramref name="allyAt"/>. A success
    /// spends the skill's 0.3 s cooldown (with cooldown recovery; a roll while it recovers is not made) and queues the
    /// summon for the minion step. True when one was queued.
    /// </summary>
    public static bool TriggerElementalRelicLocked(Player player, SpawnedMonster target, bool hit, bool killed,
        (int X, int Y)? allyAt = null)
    {
        bool rareHit = hit && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        if (!CurrentGameWork || !target.Hostile || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !rareHit && !killed) return false;
        var contact = allyAt ?? player.Walk.Position(AreaTime(player));
        bool queued = RollFor(player, allyAt);
        foreach (var ally in player.Instance.PlayersExcept(player.Id))
            if (ally.PlayerLife > 0 && !ally.Closed && !ally.LeavingArea && ReferenceEquals(player.Instance, ally.Instance))
                queued |= RollFor(ally, contact);
        return queued;

        bool RollFor(Player recipient, (int X, int Y)? at)
        {
            if (RelicTriggerOf(recipient) is not { } relic) return false;
            var (grant, radius) = relic;
            double now = AreaTime(recipient);
            if (at is { } ally && Dist(ally, recipient.Walk.Position(now)) > radius) return false;
            if (now < recipient.SkillReadyAt.GetValueOrDefault(grant.Effect) - 1e-9) return false;
            var skills = SkillsFor(recipient);
            var own = skills.EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
            int chance = Stat.SkillTriggeredByNearbyAlliesKillOrHitRareUniquePctChance is var c ? own.GetValueOrDefault(c) : 0;
            bool success = rareHit && recipient.Minions.Random.Next(100) < chance
                || killed && recipient.Minions.Random.Next(100) < chance;
            if (!success) return false;
            if (SingleUseCooldown.ForSkill(skills, Stats, grant.Effect, grant.Level, CharacterPlayerStats(recipient), own)
                is not { } plan) return false;
            plan = WithAreaCooldown(recipient, plan, CharacterPlayerStats(recipient));
            var state = CooldownStateLocked(recipient, grant.Effect, plan, now);
            if (!state.TryUse(now, plan)) return false;
            recipient.SkillReadyAt[grant.Effect] = now + state.RemainingSeconds;
            recipient.Minions.PendingRelics++;
            return true;
        }
    }

    // A granted skill resolved like a gem: its own stats at the granted level and the aura markers SupportedSkillAt
    // adds. No EffectiveGemLevel or GemQualityBonus: those raise gems.
    static SupportedGem GrantedSupportedSkill(Player player, PassiveGrantedSkills.Grant grant, ushort skillId,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlySet<uint>? inactive)
    {
        var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        // Pearl of Tsoatha's "Skills granted by your Passive Tree are Supported by ..." rolls.
        IReadOnlyList<GemSupports.Applied> supports = [];
        var candidates = PearlSupports(player, skillId, PearlPassiveTree, equipment, inactive);
        if (candidates.Count > 0)
        {
            supports = ResolveEquippedSupports(player, grant.Effect, grant.Level, [.. candidates], equipment, inactive, sourceIsGem: false);
            ApplySupportStats(player, own, supports);
            AddIntensityBaseStats(player, grant.Effect, own);
        }
        ApplySkillSpecificStats(player, grant.Effect, own);
        MasteryMechanics.ApplyTaggedSkillStats(player, grant.Effect, own, supports);
        if (SkillsFor(player).IsAura(grant.Effect, supports.Select(s => s.Effect.Row))) own[OwnAuraRestriction.BaseAura] = 1;
        own[OwnAuraRestriction.Aura] = OwnAuraRestriction.IsAura(own) ? 1 : 0;
        return new(grant.Effect, grant.Level, 0, supports, own, Granted: true);
    }

    sealed class FootstepTimer { public bool Has, Running; public double Last = double.NaN; }
    static readonly RuleTable<PlayerUpdatesState, FootstepTimer> FootstepTimers = new();

    static IEnumerable<PassiveGrantedSkills.Grant> FootstepGrantsOf(Player player)
    {
        ushort[] nodes = EffectivePassiveGrantNodes(player, includeJewelNodes: true);
        foreach (var g in (LeagueFor(player).HardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes))
            if (PassiveGrantedSkills.IsFootstepSkill(g.EffectId)) yield return g;
        var seenItemEffects = new HashSet<(int Effect, int Level)>();
        foreach (var g in WornGrantedSkillsOf(player))
            if (PassiveGrantedSkills.IsFootstepSkill(g.EffectId) && !IsInactive(player, g.Host)
                && seenItemEffects.Add((g.Effect, g.Level)))
                yield return new(0, 0, g.Effect, g.EffectId, g.Level);
    }

    // The player's footstep skills (Abberath's Fury): every frame of the area moves the run animation's clock and
    // triggers each skill once per footstep it passed, while the character has a footstep skill. A stats update (the
    // passives or equipment changed) starts it again (WakeFootsteps). A pause stops the area's frames, so the clock stands still.
    static void WakeFootsteps(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        bool has = FootstepGrantsOf(player).Any();
        var timer = FootstepTimers.GetOrCreateValue(updates);
        lock (timer)
        {
            timer.Has = has;
            if (!has || timer.Running) return;
            timer.Running = true;
            timer.Last = updates.Schedule.Now(player);
        }
        EveryFrameAsPlayer(player, () =>
        {
            lock (timer)
            {
                if (timer.Has && PlayerUpdatesCurrent(player, updates)) return true;
                timer.Running = false;
                return false;
            }
        }, async player =>
        {
            double now = updates.Schedule.Now(player);
            int steps;
            if (!PlayerUpdatesCurrent(player, updates) || player.Paused || now <= timer.Last) return;
            steps = FootstepsDue(player, ref player.FootstepRun, timer.Last, now);
            timer.Last = now;
            if (steps == 0) return;
            foreach (var skill in FootstepSkills(player, now))
                for (int i = 0; i < steps && PlayerUpdatesCurrent(player, updates); i++)
                    await TriggerFootstepSkill(player, skill);
        });
    }

    // One poll of the run animation's clock, from → now, and the footsteps it passed. The clock runs while the player walks
    // (until Walk.ArrivesAt; a movement skill's blink is no walk) at the walk's speed over the base speed, so movement speed
    // and chill change the step rate (the wiki: movement speed raises the frequency). It starts over when the walk ends, as
    // the run animation does.
    // Shield Charge walks its charge (ShieldCharge.cs), so it takes steps at the charge speed, as the wiki says.
    public static int FootstepsDue(Player player, ref double run, double from, double now)
    {
        double before = run, until = Math.Min(now, player.Walk.ArrivesAt);
        if (until > from) run += (until - from) * player.Walk.Speed / WalkSpeed;
        if (run <= before)
        {
            if (now >= player.Walk.ArrivesAt) run = 0;
            return 0;
        }
        var rig = VisualClassFor(player).AnimatedObject;
        int steps = PassiveGrantedSkills.Footsteps(before, run, Animations.RunClip(rig, AnimationWeaponProfileFor(player)));
        if (now >= player.Walk.ArrivesAt) run = 0;
        return steps;
    }

    // The footstep skills that trigger now: none while the player is dead, leaving, frozen or stunned, in town or in the
    // grace period, nor a disabled one (Devout of Gruthkul's "Your Spells are disabled": the wiki says it disables Abberath's
    // Fury).
    public static IReadOnlyList<PassiveGrantedSkills.Grant> FootstepSkills(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || PlayerActionBlocked(player, now, now)) return [];
        var skills = FootstepGrantsOf(player).ToList();
        if (skills.Count == 0 || InTown(player) || InGracePeriod(player)) return [];
        return [.. skills.Where(s => ActorSkillDisabledCore(player, s.Effect, null) is null)];
    }

    // A granted spell's hit (no gem, no supports): its base damage with the player's increases, added damage and conversion,
    // as a supported spell's (SupportedHitFor); Spell Skills deal no Damage zeroes it (SkillDamageContext).
    public static DamagePacket GrantedSpellHit(Player player, int effect, int level) => GrantedSpell(player, effect, level).Hit;

    // The hit, and what its ignite takes: the flat damage (base and added, after conversion, before any increase; wiki
    // Ignite), the caster's and the skill's stats and the damage context.
    public static (DamagePacket Hit, DamagePacket Flat, Dictionary<uint, int> Stats, SkillDamageContext Context) GrantedSpell(
        Player player, int effect, int level)
    {
        var caster = FinalPlayerStats(player).ToDictionary(v => v.Item1, v => v.Item2);
        var stats = MergeSkillStats(caster, SkillsFor(player).EffectStats(effect, level).ToDictionary(v => v.Item1, v => v.Item2));
        int Get(uint k) => stats.GetValueOrDefault(k);
        var plan = SkillHitPlan.ForSkill(SkillsFor(player), effect, level);
        var context = new SkillDamageContext(plan.Kind, caster);
        if (!plan.CanHit) return (DamagePacket.Empty, DamagePacket.Empty, stats, context);
        var conversion = DamageStats.Conversion(stats, Stats, attack: false);
        double effectiveness = AddedEffectiveness(player, effect, level);
        var hit = SpellDamage.Packet(plan.SpellBase, Get, effectiveness).Convert(conversion);
        var flat = DamageStats.RawAdded(plan.SpellBase, Get, spell: true, effectiveness: effectiveness).Convert(conversion);
        return (context.Hit(hit), flat, stats, context);
    }

    // One footstep's skill (Abberath's Fury): its explosion art where the player stands, and a spell hit on every living
    // hostile monster within its radius (FootstepExplosionRadius grown by area of effect, SkillArea) of the player, as an
    // area spell's sweep (AreaSkillHit) without a gem: no cost, no cast time, crits and rolls per monster, every hit before
    // the sweep's deaths. A landed hit ignites a surviving monster with its 25% chance or a critical strike (IgniteFromHit).
    public static async Task TriggerFootstepSkill(Player player,
        PassiveGrantedSkills.Grant skill)
    {
        var rules = CombatLifetime; var source = AscendancyPolicies.SourceOwner(player);
        bool CurrentSource() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules) && source?.IsActive != false
            && ReferenceEquals(AscendancyPolicies.SourceOwner(player), source);
        if (!CurrentSource() || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        IReadOnlyDictionary<uint, int> own;
        (uint, int)[]? supportModifiers = null;
        if (skill.Node != 0)
        {
            if (!player.Character.Passives.Contains(skill.Node) && !player.Character.MainAscendancy.Allocated.Contains(skill.Node)
                && !JewelAllocatedNodes(player).Contains(skill.Node) && ForbiddenPassives.GrantedFor(player) != skill.Node) return;
            own = SkillsFor(player).EffectStats(skill.Effect, skill.Level).ToDictionary(v => v.Item1, v => v.Item2);
        }
        else
        {
            var wornSource = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
                && s.WornGrant is { } w && w.Effect == skill.Effect && w.Level == skill.Level && !IsInactive(player, w.Host));
            if (wornSource is not null)
            {
                var supported = SupportedSkill(player, wornSource.Id);
                own = supported.Stats;
                supportModifiers = [.. supported.Supports.SelectMany(support => support.Stats).Select(stat => (stat.Key, stat.Value))];
            }
            else if (WornGrantedSkillsOf(player).Any(g => g.Effect == skill.Effect && g.Level == skill.Level && !IsInactive(player, g.Host)))
                own = SkillsFor(player).EffectStats(skill.Effect, skill.Level).ToDictionary(v => v.Item1, v => v.Item2);
            else return;
        }
        var area = SkillAreaStats(player, own, skill.Effect);
        int radius = SkillArea.Radius(PassiveGrantedSkills.FootstepExplosionRadius,
            name => name is var k ? area.GetValueOrDefault(k) : 0, spell: true);
        string? art = Art.Animated(PassiveGrantedSkills.ExplosionArtVariation, 0);
        (int X, int Y) at;
        uint? effectObject = null;
        List<(uint Id, SpawnedMonster M)> targets;
        using (ProjectileMutation(player))
        {
            if (!CurrentSource() || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused) return;
            double now = ProjectileWorldTime(player);
            at = player.Walk.Position(now);
            targets = [.. player.Area.MonstersNear(at, radius).Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0 }
                && Dist(e.Value.Walk.Position(now), at) <= radius).Select(e => (e.Key, e.Value))];
            if (art is not null) effectObject = player.TakeObjectId();
        }
        if (effectObject is uint obj)
            await SendWorldCreate(player, obj, () =>
            {
                if (!CurrentSource() || player.Closed || player.LeavingArea || player.PlayerLife == 0) return null;
                AddTemporarySkillEffect(player, obj, PassiveGrantedSkills.ExplosionArtMs / 1000.0);
                return InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, art!).Blob());
            }, wake: true);
        if (!CurrentSource() || targets.Count == 0) return;

        using (ProjectileMutation(player))
        {
            // Revalidate the actual grant after visual output. A refunded/retired source cannot admit a stale plan.
            if (!CurrentSource() || player.Closed || player.LeavingArea
                || player.RageRetired || player.PlayerLife == 0 || player.Paused || !FootstepSkills(player, ProjectileWorldTime(player)).Contains(skill)) return;
            using var statScope = new PlayerStatScope(player, fresh: true);
            var playerStats = FinalPlayerStats(player).ToDictionary(v => v.Item1, v => v.Item2);
            int Player(uint k) => playerStats.GetValueOrDefault(k);
            int Own(uint k) => own.GetValueOrDefault(k);
            var merged = MergeSkillStats(playerStats, own);
            // Elemental Overload's per-skill window for this granted spell (see WithElementalOverload).
            AddElementalOverload(player, skill.EffectId, merged);
            int Merged(uint k) => merged.GetValueOrDefault(k);
            var plan = SkillHitPlan.ForSkill(SkillsFor(player), skill.Effect, skill.Level);
            if (!plan.CanHit) return;
            var context = new SkillDamageContext(plan.Kind, playerStats);
            double effectiveness = AddedEffectiveness(player, skill.Effect, skill.Level);
            var raw = DamageStats.RawAdded(plan.SpellBase, Merged, spell: true, effectiveness);
            var conversion = DamageStats.Conversion(merged, Stats, attack: false);
            var types = Supports.Of(skill.Effect)?.Types.ToHashSet();
            long additionalIncreased = PlayerHitDamage.VsBlindedDamageStat is var damageKey
                ? (long)playerStats.GetValueOrDefault(damageKey) + own.GetValueOrDefault(damageKey) : 0;
            int staffSpell = Merged(Stat.SpellStaffDamagePlusPct) is int staff and not 0
                && WeaponTypeDamage.FamilyOf(WeaponFor(player).ItemClass) == "staff" ? staff : 0;
            var poacherType = AddedDamageTarget(Merged) ?? DamageType.Physical;
            // The ailment rows already hold Covered in Spiders' less damage (AilmentPanelStats.SupportMore).
            var ailmentContext = Player(Stat.CoveredInSpidersDamagePlusPctFinal) == 0 ? context : context with
            {
                ActualCaster = playerStats.Where(v => v.Key != Stat.CoveredInSpidersDamagePlusPctFinal)
                    .ToDictionary(v => v.Key, v => v.Value),
            };
            double fireFactor = ailmentContext.OverTime(new(DamageType.Fire, 1, 1)).DamagePerSecond;
            double chaosFactor = ailmentContext.OverTime(new(DamageType.Chaos, 1, 1)).DamagePerSecond;
            AreaSkillDamageProfile Profile(long increased, int webs = 0, DamageRange addedPhysical = default)
            {
                increased += SpiderDamageIncrease(Merged, webs);
                var woven = SpiderRawDamage(raw, Merged, webs, effectiveness);
                var hit = context.Hit(PlayerHitDamage.Resolve(woven.Add(poacherType, addedPhysical.Scale(effectiveness)),
                    Merged, conversion, spell: true,
                    area: Merged(Stat.IsAreaDamage) != 0, supportModifiers: supportModifiers, skillTypes: types,
                    additionalIncreased: increased + staffSpell));
                var rows = AilmentPanelStats.Compute(new("spell", Spell: true) { CapturePoisonAgainstVines = true }, woven, conversion, Merged, increased);
                var ignite = IgniteSettingsFrom(rows, "spell", Merged, player);
                var poison = PoisonSettingsFrom(rows, "spell", Merged, player: player);
                return new(hit,
                    ignite with { Min = ignite.Min * fireFactor, Max = ignite.Max * fireFactor,
                        CriticalMin = ignite.CriticalMin * fireFactor, CriticalMax = ignite.CriticalMax * fireFactor },
                    MonsterIgnites.Settings.None,
                    poison.ScaleDamage(chaosFactor));
            }
            var normalProfile = Profile(0);
            var blindedProfile = additionalIncreased == 0 ? normalProfile : Profile(additionalIncreased);
            var pen = Penetration.Of(playerStats, Stats, attack: false, own);
            var mods = HitResistMods(playerStats, own);
            int baseChance = (SkillsFor(player).SpellCritChance(skill.Effect, skill.Level) ?? 0) + Own(Stat.AdditionalBaseCriticalStrikeChance);
            int chance = SpellCriticalStrike.Chance(baseChance, Player, Own, player.Pools.SpellCriticalStrikeChancePct);
            int? vsBlinded = Player(VsBlindedCriticalStat) is not 0 and var extra
                ? SpellCriticalStrike.Chance(baseChance, Player, Own, player.Pools.SpellCriticalStrikeChancePct + (long)extra) : null;
            var vsProfane = SpellCriticalChanceVsGround(player,
                extra => SpellCriticalStrike.Chance(baseChance, Player, Own, player.Pools.SpellCriticalStrikeChancePct + extra),
                Player(VsBlindedCriticalStat));
            int multiplier = CriticalHitMultiplier((long)player.Pools.SpellCriticalStrikeMultiplier
                + Own(Stat.BaseCriticalStrikeMultiplierPlus), playerStats, own);
            var hitRolls = HitRollsFor(playerStats);
            var damageRoll = hitRolls.WithoutDamageScaling().ForSkill(Own, spell: true,
                elementalSkill: IsElementalSkill(player, skill.Effect), area: true);
            long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, own);
            bool rageGranted = false;
            var deaths = new List<(uint Id, SpawnedMonster M)>();
            var charges = new List<PlayerMinions.AcceptedCharges>();
            var reflected = new List<MonsterElementalAilments.Effect>();
            foreach (var (id, m) in targets)
            {
                // Retirement stops new contacts, while the transaction still completes its accepted hits/deaths below.
                if (!CurrentSource() || player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0 || player.Paused) break;
                if (!player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)
                    || !m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable || m.Asleep
                    || MonsterAsleep(player, id)) continue;
                double hitAt = ProjectileWorldTime(player);
                int webs = m.SpiderWebs.Count(hitAt);
                var added = PoachersAddedPhysical(m, hitAt);
                bool blinded = Blinded(player, id);
                var profile = webs > 0 || !added.IsZero
                    ? Profile(blinded ? additionalIncreased : 0, webs, added)
                    : blinded ? blindedProfile : normalProfile;
                int blockedPct = MonsterBlocks(m, AreaRng(player), spell: true, AreaTime(player), own, playerStats,
                    player.Id) ? MonsterBlockedDamagePct(m) : -1;
                if (blockedPct == 0) continue;
                var targetRoll = damageRoll.Against(m, hitAt);
                var rolled = targetRoll.RollBeforeCritical(profile.Hit, AreaRng(player), criticalDoubleDamage, out var lightningLuck);
                bool twiceCritical = false;
                bool critical = CanCritTarget(m, playerStats, hitAt)
                    && RollCriticalStrike(player, CriticalChanceOn(player, id, chance, vsBlinded, vsProfane),
                        out twiceCritical, own, attack: false, playerStats: playerStats);
                rolled = targetRoll.CompleteCriticalMultiplier(rolled, AreaRng(player), critical, criticalDoubleDamage, lightningLuck);
                rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, hitAt, playerStats);
                var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack: false, hitAt, mods,
                    PenetrationAgainst(player, id, hitAt, pen),
                    hitRolls.InvertsResistance(AreaRng(player)), AreaRng(player), additionalElementalTakenPct: witheredElemental,
                    cannotSuppress: TargetStateModifiers.CannotSuppressSpell(m, hitAt, player.Id, playerStats, own));
                if (critical) damage = DamageModel.CriticalDamage(damage,
                    BifurcatedCriticalMultiplier(CriticalMultiplierOn(m, multiplier, hitAt, playerStats, own, player), twiceCritical));
                int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: true, hitAt, damage, takenRules);
                var cull = Cull.Of(playerStats, own, critical, spell: true);
                if (blockedPct > 0)
                {
                    ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, hitAt,
                        cannotKill: cull.PreventsKill(m, hitAt), skillStats: own);
                    continue;
                }
                double arctic = MonsterArcticArmourFactor(m, ProjectileWorldTime(player));
                var stun = OwnerStun(player, skill.Effect, m, MonsterArcticInt(damage, arctic), mitigated, melee: false, spell: true, critical, playerStats, own);
                cull = StunCullsLocked(ref stun, cull, m, playerStats, own, hitAt, AreaRng(player));
                var applied = ApplyTypedMonsterHitLocked(player, m, damage, chaosDamage, playerStats: playerStats,
                    cull: cull, critical: critical, breakdown: mitigated);
                if (applied is not null) ApplyMonsterReflectToPlayerLocked(player, id, m, MonsterArcticPacket(mitigated, arctic),
                    MonsterArcticInt(damage, arctic), critical, hitAt, playerStats, own, takenRules, spell: true);
                if (applied is { StageStarts: true } staged)
                {
                    CommitBossStage(player, id, m, ProjectileWorldTime(player));
                    applied = staged with { StageStarts = false };
                }
                if (applied is not null)
                    AilmentsOnHitLocked(player, id, m, mitigated, spell: true, critical, multiplier, playerStats, own, hitAt,
                        AreaRng(player), sourceEffect: skill.Effect, reflected: reflected, poison: profile.Poison,
                        blind: BlindHitInput.Capture(playerStats, own));
                if (applied is not null && !rageGranted) rageGranted = RageOnHitLocked(player, attack: false, melee: false, critical, own);
                if (applied is not null && m.Life == 0 && profile.Ignite.CanIgnite(rolled))
                    KillIgnitedLocked(player, m, profile.Ignite, critical, hitAt, playerStats: playerStats, skillStats: own);
                if (applied is not null && m.Life > 0 && rolled[DamageType.Fire].Max > 0)
                    foreach (var packet in IgniteOnHitLocked(player, id, m, profile.Ignite, critical, hitAt) ?? [])
                        player.Minions.OutputQueue.Add(new(packet, $"0x01c1/0x01c2 monster 0x{id:x} ignited by {skill.EffectId}", id, m));

                if (applied is not { } landed) continue;
                player.RecentEvents.RecordCriticalOutcome(hitAt, critical);
                if (critical && HasElementalOverload(playerStats))
                    player.RecentEvents.RecordSkillCrit(skill.EffectId, AreaTime(player), true);
                if (critical)
                {
                    CommitAcceptedCritFlasksLocked(player, playerStats, AreaTime(player));
                    MaybeCreateProfaneGroundLocked(player, m.Walk.Position(hitAt), playerStats);
                }
                CommitAcceptedHitLocked(player, id, m, landed, damage, hitAt,
                    $"{skill.EffectId} (footstep){(critical ? " (critical)" : "")}", playerKill: true, deferKill: true, stun: stun);
                if (m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.RareHit);
                var facts = ChargeHitFacts(player, m, hitAt);
                charges.Add(new(false, critical, m.Rarity, skill.EffectId, own, id == targets[0].Id, hitAt, landed.Life == 0,
                    facts.Frozen, Bleeding: facts.Bleeding, Marked: facts.Marked, SelfBleeding: facts.SelfBleeding,
                    SelfPoisoned: facts.SelfPoisoned) { NoArmour = facts.NoArmour });
                if (landed.Life == 0) deaths.Add((id, m));
            }
            // All accepted hit consequences and reflected ailments precede the sweep's attributed kills.
            if (reflected.Count > 0) ReflectAilmentsLocked(player, reflected, ProjectileWorldTime(player), playerStats, AreaRng(player));
            foreach (var (id, m) in deaths) CommitAcceptedKillLocked(player, id, m, ProjectileWorldTime(player), playerKill: true, charges);
            if (charges.Count > 0) CommitAcceptedChargeBatchLocked(player, charges, playerStats);
        }
        await PublishMinionOutcomesFor(player, rules);
    }

    // The current footstep role removes accepted temporary art at its pause-clock deadline, including
    // art created before replacement. Permanent connection state holds only object ids and deadlines.
    // Polled every 50 ms: with no temporary art at all there is nothing to remove, so the send gate and the area's frame
    // are left alone (a racy read of the count only delays a removal to the next poll).
    /// <summary>A short-lived effect object the player is shown, removed after <paramref name="seconds"/>. Under the
    /// Monsters lock.</summary>
    public static void AddTemporarySkillEffect(Player player, uint id, double seconds)
    {
        player.TemporarySkillEffects[id] = AreaTime(player) + seconds;
        AfterAsPlayer(player, seconds, SendTemporarySkillEffects);
    }

    public static Task SendTemporarySkillEffects(Player player) =>
        player.TemporarySkillEffects.Count == 0 ? Task.CompletedTask : SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return null;
            double now = AreaTime(player);
            var due = player.TemporarySkillEffects.Where(p => p.Value <= now).Select(p => p.Key).ToArray();
            if (due.Length == 0) return null;
            foreach (uint id in due) player.TemporarySkillEffects.Remove(id);
            var records = new WorldRecordBuilder(player, admission);
            foreach (uint id in due) records.Remove(id);
            return records.Build();
        });
}
