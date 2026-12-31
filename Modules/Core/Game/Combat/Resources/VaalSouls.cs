using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public sealed record SoulTransfer(string Character, DateTime At, VaalSoulState.Carried State, double PreventionRemaining);
    public static readonly ConcurrentDictionary<uint, SoulTransfer> CarriedVaalSouls = new();

    const string VaalUseHistory = "vaal_skill_uses_last_eight_seconds";

    static bool ShepherdOfSouls(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.KeystoneShepherdOfSouls) > 0;

    static int RecentVaalUseCount(Player player) => player.RecentEvents.CountIndexed(VaalUseHistory,
        VaalResourceTime(player), distinctWindow: 0, totalWindow: RecentEvents.EightSecondWindow).Total;

    static void RecordShepherdVaalUse(Player player, double now)
    {
        player.RecentEvents.RecordIndexed(VaalUseHistory, 0, now, RecentEvents.EightSecondWindow);
        RefreshShepherd();
        var session = ProjectilesFor(player);
        var lifetime = CombatLifetime;
        session.ScheduleContact(ProjectileRuntime.Time(now + RecentEvents.EightSecondWindow),
            () => ReferenceEquals(lifetime, CombatLifetime) && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea,
            RefreshShepherd);

        void RefreshShepherd()
        {
            if (!ShepherdOfSouls(CharacterPlayerStats(player))) return;
            RefreshVaalSouls(player, onlyWhenChanged: true);
            player.PlayerSkillsCache = null;
            SkillDynamic.MarkChanged(player, SkillDynamicKey.RecentVaalUses);
            if (!PublishByFrame(player, PlayerStatChange.Panel)) PresentStats(player);
        }
    }

    static long VaalSoulMultiplier(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, uint key)
    {
        bool aura = key == VaalSoulCost.AuraMultiplier;
        long value = (long)playerStats.GetValueOrDefault(key) + own.GetValueOrDefault(key)
            + playerStats.GetValueOrDefault(Stat.VaalSkillSoulRequirementPlusPct)
            + own.GetValueOrDefault(Stat.VaalSkillSoulRequirementPlusPct);
        if (!aura)
        {
            value += (long)playerStats.GetValueOrDefault(Stat.NonAuraVaalSkillsSoulRequirementPlusPct)
                + own.GetValueOrDefault(Stat.NonAuraVaalSkillsSoulRequirementPlusPct);
            if (own.GetValueOrDefault(VaalSoulCost.Aura) == 0 && ShepherdOfSouls(playerStats))
                value += 100L * SkillDynamic.RecordInt(SkillDynamicKey.RecentVaalUses, RecentVaalUseCount(player));
        }
        return value;
    }

    // Only the proved native getter inputs are projected. Explicit development values win, including zero,
    // except that an absent or explicit 0 on 14270 is projected as 1 when effective mult <= -100 (#2792).
    public static int VaalSoulInput(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, uint key)
    {
        // The selector describes this skill, not the caster. Only an explicit developer replacement is global.
        if (key == VaalSoulCost.Aura) return own.GetValueOrDefault(key);
        if (key is VaalSoulCost.AuraMultiplier or VaalSoulCost.NonAuraMultiplier)
            return (int)Math.Clamp(VaalSoulMultiplier(player, playerStats, own, key), int.MinValue, int.MaxValue);
        long value = (long)playerStats.GetValueOrDefault(key) + own.GetValueOrDefault(key);
        // Priest of Yaomac: "Vaal Skills require 30% less Souls per Use", a multiplier of its own.
        if (key == VaalSoulCost.FinalPercent)
        {
            value = (100 + value) * (100 + (long)playerStats.GetValueOrDefault(Stat.AlternateAscendancyVaalSkillSoulRequirementPlusPctFinal)) / 100 - 100;
            if (own.GetValueOrDefault(VaalSoulCost.Aura) == 0 && ShepherdOfSouls(playerStats))
            {
                _ = SkillDynamic.RecordInt(SkillDynamicKey.RecentVaalUses, RecentVaalUseCount(player));
                value = (100 + value) / 5 - 100;
            }
        }
        // 0x20 updates cached skill+0xf0 (0x141eeef80, read from [rbp+0xb8] at 0x14219df86..0x14219dfa9), which
        // clears the tooltip counter, while 14270 = 1 (read dynamically from [this+0x138]) is also needed to clear
        // the separate, still-unmapped client [Not enough souls] cast check when mult <= -100 (#2792).
        if (key == VaalSoulCost.NoSouls && value == 0)
        {
            uint multKey = own.GetValueOrDefault(VaalSoulCost.Aura) != 0
                ? VaalSoulCost.AuraMultiplier : VaalSoulCost.NonAuraMultiplier;
            if (VaalSoulMultiplier(player, playerStats, own, multKey) <= -100) return 1;
        }
        return (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    public static void PublishVaalSoulInputs(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, Dictionary<uint, int> stats)
    {
        foreach (uint key in VaalSoulCost.Inputs) stats[key] = VaalSoulInput(player, playerStats, own, key);
    }

    readonly record struct VaalSourceInputs(PlayerInventories Items, long ItemChanges, long GemContent, LeagueRuntime League, int Class,
        GemRequirementInputs Requirements,
        bool Alive, bool God, List<ushort> Passives, int PassivesCount,
        AscendancyProgress Ascendancy, int DescendancyCount, int ClusterCount, int TattooRevision,
        IReadOnlyDictionary<ushort, ushort> Masteries, long ExecutableRevision, long HooksRevision);

    sealed class VaalRefreshCache
    {
        public VaalSourceInputs? Inputs;
        public IReadOnlySet<uint>? Inactive;
        public EnergyBladeState? Blade;
        public IReadOnlyDictionary<uint, int>? FrameStats;
        public bool HasCandidates;
        public HashSet<uint>? AttackRows, HarvestRows;
        public bool Shepherd;
        public int RecentUses;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, VaalRefreshCache> VaalRefreshCaches = new();

    // Reconcile before an await as well as at the send gate so inactive weapon-set or unsocketed Vaal gems immediately
    // park their stored souls in dormant state (preserving them within the instance without gaining new souls while inactive).
    public static void RefreshVaalSouls(Player player) => RefreshVaalSouls(player, onlyWhenChanged: false);

    static bool PendingUtilityFlaskStats(Player player) =>
        FrameStatsOf.TryGetValue(player, out var frame) && PendingUtilityFlaskStats(frame);

    static bool PendingUtilityFlaskStats(FrameStats? frame) =>
        frame is { ByFrame: true, Graph: { } graph } && graph.RulePending((int)PlayerStatStep.UtilityFlasks);

    static void RefreshVaalSouls(Player player, bool onlyWhenChanged, bool freshStats = false)
    {
        if (player.VaalSoulsRetired || player.Closed) return;
        var items = ItemsOf(player);
        var character = player.Character;
        var league = LeagueFor(player);
        var stats = FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame ? frame.Graph?.Values : null;
        // Gem experience beneath a level boundary is unsaved and does not change its soul source.
        // The gem level-up path refreshes immediately when an unsaved change crosses that boundary.
        var inputs = new VaalSourceInputs(items, items.Changes, items.GemContent, league, character.ClassRow,
            GemRequirementInputs.Of(player), player.PlayerLife > 0, player.God,
            character.Passives, character.Passives.Count, character.MainAscendancy,
            character.DescendancyNodes.Count, character.ClusterPassives.Count, character.TattooRevision,
            character.MasteryEffects, GameEvents.GrantedSkillExecutable.Revision,
            GameHooks.SkillHooksRevision);
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var blade = CurrentEnergyBlade(player); // Hides the skills its weapon grants.
        var cache = VaalRefreshCaches.GetOrCreateValue(player);
        if (cache.Inputs == inputs && SameInactiveItems(cache.Inactive, inactive) && ReferenceEquals(cache.Blade, blade)
            && (!cache.HasCandidates && !player.VaalSouls.HasSources
            || onlyWhenChanged && ReferenceEquals(cache.FrameStats, stats)
                && (!cache.Shepherd || cache.RecentUses == RecentVaalUseCount(player)))) return;
        var playerStats = freshStats || PendingUtilityFlaskStats(frame)
            ? CharacterPlayerStatsSnapshot(player, out _, out _)
            : CharacterPlayerStats(player);
        var requirements = CurrentGemRequirements(player);
        var skills = SkillsFor(player);
        var sources = new List<(uint, uint)>();
        bool hasCandidates = false;
        cache.AttackRows?.Clear();
        cache.HarvestRows?.Clear();
        foreach (var gem in PlayerSkillSourcesAt(character.Name, requirements.Equipment, requirements.Inactive, league,
            GrantedSkillsOf(player), WornGrantedSkillsOf(player, requirements.Equipment)))
        {
            if (skills.VaalBudget(gem.Effect, gem.Level) is null) continue;
            hasCandidates = true;
            if (!gem.Active) continue;
            var supported = SupportedSkillAt(player, gem.Id, requirements);
            if (!supported.RequirementsMet || skills.VaalBudget(gem.Effect, supported.Level) is not { } definition) continue;
            var own = supported.Stats;
            int required = VaalSoulCost.Required(definition.BaseCost,
                name => VaalSoulInput(player, playerStats, own, name));
            if (skills.IsAttack(gem.Effect)
                && VaalSoulInput(player, playerStats, own, Stat.VaalAttackRageCostInsteadOfSoulsPerUse) != 0)
                required = 0;
            if (skills.IsAttack(gem.Effect)) (cache.AttackRows ??= []).Add(definition.ActiveSkillsRow);
            if (skills.IsSpell(gem.Effect) && (skills.HasType(gem.Effect, "Damage")
                || skills.HasType(gem.Effect, "DamageOverTime") || skills.HasType(gem.Effect, "Minion")))
                (cache.HarvestRows ??= []).Add(definition.ActiveSkillsRow);
            int uses = ActorScale.Saturate((long)definition.StoredUses
                + VaalSoulInput(player, playerStats, own, Stat.VaalSkillStoreUsesPlus));
            sources.Add((definition.ActiveSkillsRow, VaalSoulCost.Capacity(required, Math.Max(0, uses))));
        }
        player.VaalSouls.Reconcile(sources);
        cache.Inputs = inputs;
        cache.Inactive = inactive;
        cache.Blade = blade;
        cache.FrameStats = stats;
        cache.HasCandidates = hasCandidates;
        cache.Shepherd = hasCandidates && ShepherdOfSouls(playerStats);
        cache.RecentUses = cache.Shepherd ? RecentVaalUseCount(player) : 0;
    }

    // Called with Life=0/Dead=true in the SAME Monsters section as the lethal mutation, before notification awaits.
    // Shared hit paths do not carry an object ID; resolve actual ownership here without accepting another recipient.
    public static void CollectVaalSoulAtDeathLocked(Player player, SpawnedMonster monster)
    {
        if (monster.Life != 0 || !monster.Dead || monster.SoulKillProcessed) return;
        GameEvents.FreezeKillRecipients(player, monster);
        if (monster.CaptureRitualTribute is not null) monster.RecordRitualTributeAtDeath(player, AreaTime(player));
        // This is also the lethal mutation boundary for hits whose kill notification yields before awarding achievements.
        RecordVaalDeathFortification(player, monster);
        RefreshVaalSouls(player, onlyWhenChanged: true);
        // Keep solo kills with no budget off the fallback monster scan.
        if (!player.VaalSouls.CanGain && player.Instance?.Presence.PlayersSnapshot is not { Length: > 1 })
        {
            monster.SoulKillProcessed = true;
            return;
        }
        uint id = ResolveDeathMonsterId(player.Area, monster);
        CollectVaalSoulOnKill(player, id, monster);
    }

    static uint ResolveDeathMonsterId(GameArea area, SpawnedMonster monster)
    {
        var monsters = area.Monsters;
        uint id = monster.ObjectId;
        if (!monsters.TryGetValue(id, out var found) || !ReferenceEquals(found, monster))
            id = monsters.FirstOrDefault(kv => ReferenceEquals(kv.Value, monster)).Key;
        return id;
    }

    // Consume ineligible deaths too. Notifications may only publish current state; they never call this method.
    public static bool CollectVaalSoulOnKill(Player player, uint id, SpawnedMonster monster)
    {
        if (monster.Life != 0 || !monster.Dead || monster.SoulKillProcessed) return false;
        monster.SoulKillProcessed = true;
        if (!player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(monster, current)) return false;
        if (!monster.Hostile || monster.Variety is null) return false;
        double now = AreaTime(player);
        var at = monster.Walk.Position(now);
        DistributePartyVaalSoulsAtDeathLocked(player, id, monster, at, includeSelf: false);
        return TryGrantVaalSoulForKillLocked(player, id, monster, at, now, isKiller: true);
    }

    // On a departed-owner DoT death there is no personal killer; evaluate the runner as an ordinary recipient too,
    // while still filtering every recipient against the departed caster's party roster.
    static void CollectPartyVaalSoulsAtDeathLocked(Player runner, SpawnedMonster monster, Player? departedCaster = null)
    {
        if (monster.Life != 0 || !monster.Dead || monster.SoulKillProcessed) return;
        GameEvents.FreezeKillRecipients(runner, monster);
        if (!monster.Hostile || monster.Variety is null) return;
        uint id = ResolveDeathMonsterId(runner.Area, monster);
        if (id == 0) return;
        monster.SoulKillProcessed = true;
        double now = AreaTime(runner);
        DistributePartyVaalSoulsAtDeathLocked(runner, id, monster, monster.Walk.Position(now),
            includeSelf: true, partyOwner: departedCaster);
    }

    static uint DeathTimePartyId(Player player, GameEvents.IPartyRosterSnapshot? roster) =>
        roster is not null ? roster.PartyOf(player) : player.PartyId;

    static void DistributePartyVaalSoulsAtDeathLocked(Player source, uint id, SpawnedMonster monster,
        (int X, int Y) at, bool includeSelf, Player? partyOwner = null)
    {
        if (source.Instance is not { } instance || monster.Variety?.Id == PenancePhantasmVariety) return;
        var snapshot = instance.Presence.PlayersSnapshot;
        if (snapshot.Length == 0
            || (!includeSelf && snapshot.Length == 1 && ReferenceEquals(snapshot[0], source))) return;
        var area = source.Area;
        var anchor = partyOwner ?? source;
        var roster = GameEvents.ResolvePartySnapshot(anchor);
        uint sourceParty = DeathTimePartyId(anchor, roster);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var other = snapshot[i];
            if (!includeSelf && ReferenceEquals(other, source)) continue;
            if (!InstancePresence.IsInGame(other)) continue;
            if (!ReferenceEquals(other.Instance, instance) || !ReferenceEquals(other.Area, area)) continue;
            // Enforce roster party membership when either player is in a party; preserve unrostered (0 == 0) co-op.
            uint otherParty = DeathTimePartyId(other, roster);
            if (sourceParty != otherParty) continue;
            double otherNow = AreaTime(other);
            if (!EligibleVaalSoulDeath(other, monster, at, otherNow)) continue;
            RefreshVaalSouls(other, onlyWhenChanged: true);
            TryGrantVaalSoulForKillLocked(other, id, monster, at, otherNow, isKiller: false);
        }
    }

    static bool TryGrantVaalSoulForKillLocked(Player player, uint id, SpawnedMonster monster, (int X, int Y) at,
        double now, bool isKiller)
    {
        if (!player.VaalSouls.CanGain || !EligibleVaalSoulDeath(player, monster, at, now)) return false;
        // The sources are reconciled by the equipment and skill seams (RefreshVaalSouls there); a kill only adds one
        // soul to what they set. Reading the whole player stat snapshot and every supported Vaal gem here cost 2-3 ms
        // per corpse in a pack (measured 2026-11-18), and the prevention it read is this connection's own deadline
        // (WithVaalPrevention publishes has_soul_gain_prevention from it). Vaal Immortal Call holds soul gain for
        // its duration (the buff's cannot_gain_souls); its state is a cheap table read, not a stat build.
        double preventionNow = Math.Max(VaalResourceTime(player), now);
        bool held = VaalImmortalCallActive(player, now);
        var stats = held || player.VaalPreventionUntil > preventionNow ? null : CharacterPlayerStats(player);
        if (stats is null || SoulGainPreventedByStats(stats))
        {
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Vaal soul not gained from monster 0x{id:x}: " +
                    $"{(held ? "Vaal Immortal Call" : "soul gain prevention")} (t={preventionNow:0.000})");
            return false;
        }
        // Penance Mark phantasms have their own chance, consumed once by the death funnel.
        if (monster.Variety?.Id == PenancePhantasmVariety)
            return isKiller
                && GameServer.Core.World.RandomRolls.Chance(
                    stats.GetValueOrDefault(Stat.PenanceMarkPhantasmsChanceToGrantVaalSoulOnDeathPct),
                    100, AreaRng(player))
                && player.VaalSouls.Gain();
        if (!player.VaalSouls.Gain()) return false;
        if (!isKiller) return true;
        // These are two separate sources of additional souls on an eligible kill.
        if (stats.GetValueOrDefault(Stat.ChanceToGainVaalSoulOnKillPct) is int chance and > 0
            && GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player)))
            player.VaalSouls.Gain();
        if (stats.GetValueOrDefault(Stat.GainAnAdditionalVaalSoulOnKillIfHaveRampagedRecently) != 0
            && player.RecentEvents.Happened(RampagedRecently, now))
            player.VaalSouls.Gain();
        return true;
    }

    static bool EligibleVaalSoulDeath(Player player, SpawnedMonster monster, double now) =>
        EligibleVaalSoulDeath(player, monster, monster.Walk.Position(now), now);

    static bool EligibleVaalSoulDeath(Player player, SpawnedMonster monster, (int X, int Y) at, double now) =>
        monster.Hostile && monster.Variety is not null && player.Character.Name is not null
        && !player.Closed && !player.LeavingArea && !player.VaalSoulsRetired && !player.RageRetired
        && player.PendingTransfer is null && !player.Paused && player.PlayerLife > 0 && !InTown(player)
        && Dist(at, player.Walk.Position(now)) <= ExperienceRange;

    static void CollectVaalSoulOnShatterLocked(Player player, uint targetId, SpawnedMonster monster, double now,
        IReadOnlyDictionary<uint, int> stats, Random random)
    {
        int chance = stats.GetValueOrDefault(Stat.ChanceToGainVaalSoulOnEnemyShatterPct);
        if (chance <= 0 || !EligibleVaalSoulDeath(player, monster, now)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(targetId), monster)
            || player.VaalPreventionUntil > VaalResourceTime(player) || VaalImmortalCallActive(player, now)
            || SoulGainPreventedByStats(stats)) return;
        RefreshVaalSouls(player, onlyWhenChanged: true);
        if (player.VaalSouls.CanGain && GameServer.Core.World.RandomRolls.Chance(chance, 100, random)
            && player.VaalSouls.Gain())
            QueueVaalSoulPresentationLocked(player, "extra Vaal soul from shattering an enemy");
    }

    static bool SoulGainPreventedByStats(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.HasSoulGainPrevention) != 0
        || stats.GetValueOrDefault(Stat.CannotGainSouls) != 0 || stats.GetValueOrDefault(Stat.VirtualCannotGainSouls) != 0;

    const string RampagedRecently = "rampaged";

    static void HarvestVaalSoulsAtLifeThresholdLocked(Player player, SpawnedMonster monster, uint before, uint after)
    {
        if (!monster.Hostile || monster.MaxLife == 0 || !player.VaalSouls.CanGain) return;
        int count = monster.Effects[Stat.GainXVaalSoulsAt2PctLifeThresholds];
        if (count <= 0 || monster.Effects[Stat.DisableVaalSoulGainAt2PctLifeThresholds] != 0) return;
        ulong maxLife = monster.MaxLife;
        ulong Threshold(uint life) => (maxLife - Math.Min(maxLife, (ulong)life)) * 50 / maxLife;
        if (Threshold(after) <= Threshold(before)) return;
        double now = ProjectileWorldTime(player);
        if (now < monster.NextLifeThresholdSoulAt || player.Closed || player.LeavingArea || player.VaalSoulsRetired
            || player.Paused || player.PlayerLife == 0 || InTown(player) || VaalImmortalCallActive(player, now)
            || player.VaalPreventionUntil > VaalResourceTime(player)) return;
        var stats = CharacterPlayerStats(player);
        if (SoulGainPreventedByStats(stats)
            || stats.GetValueOrDefault(Stat.DisableVaalSoulGainAt2PctLifeThresholds) != 0) return;
        if (!player.VaalSouls.Gain()) return;
        for (int i = 1; i < count && player.VaalSouls.Gain(); i++) { }
        monster.NextLifeThresholdSoulAt = now + 1;
        QueueVaalSoulPresentationLocked(player, "Vaal souls from enemy life lost");
    }

    sealed class HitSoulCooldown { public double NextAt = double.NegativeInfinity; }
    static readonly RuleTable<Player, HitSoulCooldown> HitSoulCooldowns = new();

    static void HarvestVaalSoulOnHitLocked(Player player, int intervalMs, double now,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (player.Closed || player.LeavingArea || player.VaalSoulsRetired || player.Paused || player.PlayerLife == 0
            || InTown(player) || player.VaalPreventionUntil > VaalResourceTime(player)
            || VaalImmortalCallActive(player, now) || SoulGainPreventedByStats(playerStats)
            || playerStats.GetValueOrDefault(Stat.PreventVaalSoulsOnHit) != 0) return;

        var cooldown = HitSoulCooldowns.GetOrCreateValue(player);
        if (now < cooldown.NextAt || !player.VaalSouls.Gain()) return;
        cooldown.NextAt = now + intervalMs / 1000.0;
        QueueVaalSoulPresentationLocked(player, "Vaal souls from a supported attack");
    }

    static readonly string[] VaalSoulsPerSecInputs = ["per_minute"];

    internal static double VaalSoulsPerSecond(double perMinute, LeagueRuntime? league = null)
    {
        double code = Math.Max(0, perMinute) / 60.0;
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("wave13_vaal_souls_per_sec", code, VaalSoulsPerSecInputs, [perMinute], league));
    }

    static double? AdvancePassiveVaalSoulsLocked(Player player, double from, double now,
        IReadOnlyDictionary<uint, int> stats, double? carry)
    {
        int perMinute = stats.GetValueOrDefault(Stat.VaalSoulsGainedPerMinute);
        if (perMinute <= 0 || !player.VaalSouls.CanGain || player.PlayerLife == 0 || player.Closed
            || player.VaalSoulsRetired || player.Paused || InTown(player) || InGracePeriod(player)
            || player.VaalPreventionUntil > now || VaalImmortalCallActive(player, now)
            || SoulGainPreventedByStats(stats))
            return null;
        if (carry is null) return 0;
        double fromEligible = Math.Max(from, player.VaalPreventionUntil);
        double accrued = carry.Value + Math.Max(0, now - fromEligible) * VaalSoulsPerSecond(perMinute, LeagueFor(player));
        double whole = Math.Floor(accrued + 1e-9);
        bool gained = false;
        for (double i = 0; i < whole && player.VaalSouls.Gain(); i++) gained = true;
        if (gained) QueueVaalSoulPresentationLocked(player, "Vaal souls from passive gain");
        return Math.Max(0, accrued - whole);
    }

    static void QueueVaalSoulPresentationLocked(Player player, string label)
    {
        var queue = player.Minions.OutputQueue;
        if (!queue.Any(o => o.Kind == PlayerMinions.OutputKind.Vaal))
            queue.Add(new([], label, Kind: PlayerMinions.OutputKind.Vaal));
    }

    // Native UPDATE clamps against OLD capacity. Unknown rows and increases must seed first, then restore current.
    // Empty lists preserve native entries, so every removed row needs an explicit zero update.
    public static (VaalSoulSeed[] Seeds, VaalSoulUpdate[] Updates) VaalSoulChanges(Player player, bool reconcile = true)
    {
        if (reconcile) RefreshVaalSouls(player);
        return VaalSoulChangesAtGate(player, StatOutputAtGate(player));
    }

    static (VaalSoulSeed[] Seeds, VaalSoulUpdate[] Updates) VaalSoulChangesAtGate(Player player, StatOutput output)
    {
        if (output == StatOutput.Discard) return ([], []);
        var budgets = player.VaalSouls.Read();
        if (budgets.Length == 0 && player.SentVaalSouls.Count == 0) return ([], []);
        var current = budgets.ToDictionary(b => b.ActiveSkillsRow);
        var seeds = new List<VaalSoulSeed>();
        var updates = new List<VaalSoulUpdate>();
        foreach (var budget in current.Values.OrderBy(b => b.ActiveSkillsRow))
        {
            bool known = player.SentVaalSouls.TryGetValue(budget.ActiveSkillsRow, out var old);
            if (known && old == budget) continue;
            if (!known || budget.Capacity > old.Capacity) seeds.Add(new(budget.ActiveSkillsRow, budget.Capacity));
            updates.Add(new(budget.ActiveSkillsRow, budget.Current, budget.Capacity));
        }
        foreach (uint row in player.SentVaalSouls.Keys.Except(current.Keys).Order()) updates.Add(new(row, 0, 0));
        // Scoped builds need the bytes but leave the observer's baseline intact.
        if (output == StatOutput.Publish)
        {
            player.SentVaalSouls.Clear();
            foreach (var (row, budget) in current) player.SentVaalSouls.Add(row, budget);
        }
        return ([.. seeds], [.. updates]);
    }

    public static byte[] PlayerSkillsWithVaalSouls(Player player, IReadOnlyList<GrantedSkill> skills,
        IReadOnlyList<ushort> gone) =>
        [.. PlayerSkillsBatchesWithVaalSouls(player, skills, gone).SelectMany(p => p)];

    public static byte[][] PlayerSkillsBatchesWithVaalSouls(Player player, IReadOnlyList<GrantedSkill> skills,
        IReadOnlyList<ushort> gone)
    {
        var changes = VaalSoulChanges(player);
        return InstanceEntities.PlayerSkillsChangeBatches(player.Id, skills, gone, changes.Seeds, changes.Updates, CanDetonateMines(player));
    }

    public static byte[]? VaalSoulPresentation(Player player)
    {
        if (player.Closed || player.LeavingArea || player.VaalSoulsRetired) return null;
        // Nothing a client can see has changed: no source walk, no stat snapshot, no packet. This runs after every
        // kill (MonsterKilledBy, a projectile's commit), and a soul only moves on some of them.
        if (!player.VaalSouls.Unpresented) return null;
        // A gained or spent soul does not change the sources, so the presentation does not reconcile them.
        var output = StatOutputAtGate(player);
        var changes = VaalSoulChangesAtGate(player, output);
        if (output == StatOutput.Publish) player.VaalSouls.Presented();
        return changes.Seeds.Length == 0 && changes.Updates.Length == 0 ? null
            : InstanceEntities.PlayerSkillsChange(player.Id, [], [], changes.Seeds, changes.Updates, CanDetonateMines(player));
    }

    /// <summary>Whether a presentation would send anything. A cheap pre-check for the per-kill callers: an unchanged
    /// balance must not take the send gate.</summary>
    public static bool VaalSoulsUnpresented(Player player) =>
        !player.Closed && !player.LeavingArea && !player.VaalSoulsRetired && player.VaalSouls.Unpresented
        && StatOutputAtGate(player) != StatOutput.Discard;

    public static Task SendVaalSouls(Player player) =>
        VaalSoulsUnpresented(player)
            ? SendWorldRecord(player, player.Id, [], null, atGate: () => VaalSoulPresentation(player))
            : Task.CompletedTask;

    // Souls belong to the instance they were gained in (poewiki "Vaal skill"): leaving keeps the character's balance on
    // the instance it leaves; entering restores what it kept there, or starts at zero (town, hideout, a new instance).
    static readonly Store<InstanceState, ConcurrentDictionary<string, VaalSoulState.Carried>> InstanceVaalSouls = new();
    static ConcurrentDictionary<string, VaalSoulState.Carried> InstanceVaalSoulsOf(InstanceState instance) =>
        InstanceVaalSouls.GetValue(instance, _ => new ConcurrentDictionary<string, VaalSoulState.Carried>(StringComparer.OrdinalIgnoreCase));
    static uint SoulTotal(VaalSoulState.Carried state) =>
        state.Budgets.Aggregate(0u, (n, b) => n + b.Current)
        + (state.Dormant?.Aggregate(0u, (n, d) => n + d.Value) ?? 0u);

    // Same transfer policy as Rage: one successful ticket owns the prevention; loading time is frozen, no save schema.
    public static void CarryVaalSouls(Player player, uint ticket)
    {
        if (player.Closed || player.VaalSoulsRetired) return;
        RefreshVaalSouls(player);
        var state = player.VaalSouls.Carry();
        player.VaalSoulsRetired = true;
        uint total = SoulTotal(state);
        if (player.Instance is { } left)
        {
            if (total > 0) InstanceVaalSoulsOf(left)[CharacterName(player)] = state;
            else if (InstanceVaalSouls.TryGetValue(left, out var stored)) stored.TryRemove(CharacterName(player), out _);
        }
        if (GameServer.Core.Diagnostics.ServerTrace.Skills)
            Console.WriteLine($"[gateway] Vaal souls kept on the instance left (area 0x{player.Layout.Hash:x}): {total}");
        foreach (var (old, entry) in CarriedVaalSouls)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedVaalSouls.TryRemove(old, out _);
        double prevention = Math.Max(0, player.VaalPreventionUntil - VaalResourceTime(player));
        player.VaalUse = null; player.VaalPreventionUntil = 0;
        CarriedVaalSouls.TryAdd(ticket, new(CharacterName(player), DateTime.UtcNow, state, prevention));
    }

    public static void RestoreVaalSouls(Player player)
    {
        if (player.Closed || player.VaalSoulsRetired || !CarriedVaalSouls.TryGetValue(player.Ticket, out var entry)
            || entry.Character != CharacterName(player)) return;
        if (!CarriedVaalSouls.TryRemove(new KeyValuePair<uint, SoulTransfer>(player.Ticket, entry))) return;
        if (DateTime.UtcNow - entry.At <= TimeSpan.FromMinutes(5))
        {
            var kept = player.Instance is { } here && InstanceVaalSouls.TryGetValue(here, out var byCharacter)
                && byCharacter.TryRemove(CharacterName(player), out var stored)
                ? stored : null;
            if (kept is not null) player.VaalSouls.Restore(kept);
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Vaal souls on entering area 0x{player.Layout.Hash:x}: " +
                (kept is null ? "new instance, 0" : $"restored {SoulTotal(kept)}") + $" (had {SoulTotal(entry.State)} on leaving)");
            if (player.PlayerLife > 0) player.VaalPreventionUntil = VaalResourceTime(player) + entry.PreventionRemaining;
        }
    }
}
