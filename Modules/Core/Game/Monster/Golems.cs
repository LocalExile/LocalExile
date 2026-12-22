using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public static GolemCatalog GolemData = null!;
    const string GolemSaveKey = "Game.Golems";
    static int GolemStat(IReadOnlyDictionary<uint, int> stats, uint name) => name is var key ? stats.GetValueOrDefault(key) : 0;
    static int GolemEffectiveLimit(int gemGolems, Func<uint, int> playerStat) =>
        Math.Min(100, ApplyDarkMonarchLimit(GolemCatalog.Limit(gemGolems, playerStat), playerStat, "Golem"));
    static void GolemAdd(Dictionary<uint, int> stats, uint name, int value)
    { if (value != 0 && name is var key) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value); }

    static double SavedLifeFraction(SpawnedMonster monster)
    {
        if (monster.Dead || monster.Life == 0 || monster.MaxLife == 0) return 0;
        double fraction = monster.Life / (double)monster.MaxLife;
        return double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
    }

    static double SavedLifeRegeneration(double carry) =>
        double.IsFinite(carry) && carry is > -1 and < 1 ? carry : 0;

    static GolemState.MinionResourceSnapshot CaptureResources(GolemState.Golem golem, double now) =>
        new(golem.Monster.Life, SavedLifeRegeneration(golem.Regeneration), golem.ShieldPool.Capture(now));

    enum SummonReplacementFamily { Golem, Summon }

    sealed record SummonReplacementResources(uint Life, uint MaximumLife, uint EnergyShield, uint MaximumEnergyShield,
        double LifeRegeneration, EnergyShield.Snapshot EnergyShieldCapture, double CapturedAt, double LastStep);

    sealed record SummonReplacementAdmission(SummonReplacementFamily Family, GolemState.Golem Old, ushort Source,
        int Effect, int Level, int Quality, bool SummonedRecently, Dictionary<uint, int> Own, Dictionary<uint, int> Player,
        GemSkillIds.Gem Identity, StatSourcesResult Sources, object Area, object? Lifetime,
        SummonReplacementResources Resources, double SummonedAt, double LastStep, double Until,
        GemSourceLifetimes.SourceLifetime GemSource);

    sealed record FreshSummonAdmission(ushort Source, int Effect, int Level, int Quality,
        Dictionary<uint, int> Own, Dictionary<uint, int> Player, GemSkillIds.Gem Identity,
        StatSourcesKey StatSourcesKey, object Area, object? Lifetime, GemSourceLifetimes.SourceLifetime GemSource);

    sealed record LocalGolemSave(ushort Skill, int Effect, GolemState.Saved Saved,
        GemSourceLifetimes.SourceLifetime? GemSource);

    static bool SameDouble(double left, double right) =>
        BitConverter.DoubleToInt64Bits(left) == BitConverter.DoubleToInt64Bits(right);

    static bool SameStats(IReadOnlyDictionary<uint, int> left, IReadOnlyDictionary<uint, int> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out int value) && value == pair.Value);

    static SummonReplacementResources CaptureReplacementResources(GolemState.Golem golem, double at) =>
        new(golem.Monster.Life, golem.Monster.MaxLife, golem.ShieldPool.Current, golem.ShieldPool.Maximum,
            golem.Regeneration, golem.ShieldPool.Capture(at), at, golem.LastStep);

    static IReadOnlyList<PlayerSkillSource> PlayerSkillSourcesLocked(Player player)
    {
        if (BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current)
            return current.Sources ??= PlayerSkillSourcesNow(player);
        return PlayerSkillSourcesNow(player);
    }

    static IReadOnlyList<PlayerSkillSource> PlayerSkillSourcesNow(Player player)
    {
        string name = CharacterName(player);
        var equipment = ItemsOf(player).EquipmentSnapshot();
        return PlayerSkillSourcesAt(name, equipment, InactiveItems.GetValueOrDefault(name), LeagueFor(player),
            GrantedSkillsOf(player), WornGrantedSkillsOf(player, equipment));
    }

    static PlayerSkillSource? CurrentPlayerSkillSourceLocked(Player player, ushort source) =>
        PlayerSkillSourcesLocked(player).FirstOrDefault(row => row.Id == source);

    static FreshSummonAdmission? PrepareFreshSummonLocked(Player player, ushort source, SupportedGem supported,
        Dictionary<uint, int> playerStats, GemSourceLifetimes.SourceLifetime? gemSource)
    {
        var sourceRow = CurrentPlayerSkillSourceLocked(player, source);
        if (!supported.RequirementsMet || supported.Level <= 0 || supported.Quality < 0 || gemSource is null
            || sourceRow is null || !sourceRow.Active || sourceRow.Effect != supported.Effect
            || sourceRow.Identity != gemSource.Key || player.StatSourcesCache is not { } sources)
            return null;
        return new(source, supported.Effect, supported.Level, supported.Quality,
            new(supported.Stats), new(playerStats), sourceRow.Identity, sources.Key, player.Instance, CombatLifetime, gemSource);
    }

    const int MaxMinionRestoreRetries = 5;

    sealed class MinionRestoreGuard
    {
        public bool Restoring;
        public int NextIndex;
        public int Retries;
    }
    static readonly RuleTable<GolemState, MinionRestoreGuard> GolemRestoreGuards = new();
    static readonly RuleTable<SummonedMinions, MinionRestoreGuard> SummonRestoreGuards = new();

    static bool FreshSummonCurrentLocked(Player player, FreshSummonAdmission admission, bool arrival = false)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || !ReferenceEquals(player.Instance, admission.Area) || !ReferenceEquals(CombatLifetime, admission.Lifetime)
            || !player.GemSourceLifetimes.IsCurrent(admission.GemSource))
            return false;
        using var scope = new PlayerStatScope(player, fresh: true);
        var supported = SupportedSkill(player, admission.Source);
        var sourceRow = CurrentPlayerSkillSourceLocked(player, admission.Source);
        if (!supported.RequirementsMet || supported.Effect != admission.Effect
            || supported.Level <= 0 || supported.Quality < 0
            || sourceRow is not { Active: true } || sourceRow.Effect != admission.Effect
            || sourceRow.Identity != admission.Identity || sourceRow.Identity != admission.GemSource.Key)
            return false;
        // Arrival restores only require structural validity: concurrent Grace Period, aura restoration or sibling
        // minion spawns may shift StatSourcesCache.Key / playerStats while the create packet waits for its gate.
        if (arrival) return true;
        var playerStats = CharacterPlayerStats(player);
        return supported.Level == admission.Level && supported.Quality == admission.Quality
            && SameStats(supported.Stats, admission.Own) && SameStats(playerStats, admission.Player)
            && player.StatSourcesCache is { } currentStatSourcesCache
            && currentStatSourcesCache.Key.Matches(admission.StatSourcesKey);
    }

    static bool ReplacementRosterCurrentLocked(SummonReplacementFamily family, Player player, GolemState.Golem old) =>
        family == SummonReplacementFamily.Golem
            ? player.Golems.All.GetValueOrDefault(old.Id) == old
            : player.Summons.Fighters.GetValueOrDefault(old.Id) == old
                && player.Summons.Definitions.GetValueOrDefault(old.Id)?.Id == old.Definition.Id;

    static SummonReplacementAdmission? PrepareReplacementLocked(Player player, SummonReplacementFamily family,
        GolemState.Golem old, ushort source, int effect, SupportedGem supported, Dictionary<uint, int> playerStats, double now)
    {
        if (supported.Level <= 0 || supported.Quality < 0
            || old.Monster.Dead || old.Monster.Life == 0 || old.Source != source || old.Definition.Effect != effect
            || player.Area.Monsters.GetValueOrDefault(old.Id) != old.Monster || !player.Minions.Owns(old.Id, old.Monster)
            || !ReplacementRosterCurrentLocked(family, player, old))
            return null;
        var sourceRow = CurrentPlayerSkillSourceLocked(player, source);
        if (sourceRow is null || !sourceRow.Active || sourceRow.Effect != effect || player.StatSourcesCache is not { } sources
            || !supported.RequirementsMet
            || family == SummonReplacementFamily.Summon && !player.Summons.Until.ContainsKey(old.Id))
            return null;
        var gemSource = old.GemSource ?? CaptureGemSourceLifetimeLocked(player, sourceRow);
        if (gemSource is null || !player.GemSourceLifetimes.IsCurrent(gemSource) || gemSource.Key != sourceRow.Identity)
            return null;
        double until = family == SummonReplacementFamily.Summon ? player.Summons.Until[old.Id] : double.PositiveInfinity;
        if (double.IsFinite(until) && now >= until) return null;
        return new(family, old, source, effect, supported.Level, supported.Quality,
            GolemSummonedInPastEightSeconds(old, now),
            new(supported.Stats), new(playerStats), sourceRow.Identity, sources, player.Instance, CombatLifetime,
            CaptureReplacementResources(old, now), old.SummonedAt, old.LastStep, until, gemSource);
    }

    static bool SummonReplacementCurrentLocked(Player player, SummonReplacementAdmission admission)
    {
        var old = admission.Old;
        double now = AreaTime(player);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || !player.GemSourceLifetimes.IsCurrent(admission.GemSource)
            || !ReferenceEquals(player.Instance, admission.Area) || !ReferenceEquals(CombatLifetime, admission.Lifetime)
            || !ReplacementRosterCurrentLocked(admission.Family, player, old)
            || player.Area.Monsters.GetValueOrDefault(old.Id) != old.Monster || !player.Minions.Owns(old.Id, old.Monster)
            || old.Monster.Dead || old.Monster.Life == 0 || old.Source != admission.Source
            || old.Definition.Effect != admission.Effect
            || GolemSummonedInPastEightSeconds(old, now) != admission.SummonedRecently)
            return false;
        var captured = admission.Resources;
        if (old.Monster.Life != captured.Life || old.Monster.MaxLife != captured.MaximumLife
            || old.ShieldPool.Current != captured.EnergyShield || old.ShieldPool.Maximum != captured.MaximumEnergyShield
            || !SameDouble(old.Regeneration, captured.LifeRegeneration)
            || !SameDouble(old.LastStep, captured.LastStep)
            || old.ShieldPool.Capture(captured.CapturedAt) != captured.EnergyShieldCapture)
            return false;
        using var scope = new PlayerStatScope(player, fresh: true);
        var playerStats = CharacterPlayerStats(player);
        var supported = SupportedSkill(player, admission.Source);
        var sourceRow = CurrentPlayerSkillSourceLocked(player, admission.Source);
        if (!supported.RequirementsMet || supported.Effect != admission.Effect
            || supported.Level <= 0 || supported.Quality < 0
            || supported.Level != admission.Level || supported.Quality != admission.Quality
            || !SameStats(supported.Stats, admission.Own) || !SameStats(playerStats, admission.Player)
            || sourceRow is null || !sourceRow.Active || sourceRow.Effect != admission.Effect
            || sourceRow.Identity != admission.Identity
            || sourceRow.Identity != admission.GemSource.Key
            || player.StatSourcesCache is not { } sources || !ReferenceEquals(sources, admission.Sources)
            || !sources.Key.Matches(admission.Sources.Key))
            return false;
        if (admission.Family == SummonReplacementFamily.Summon
            && (!player.Summons.Until.TryGetValue(old.Id, out double until)
                || !SameDouble(until, admission.Until) || double.IsFinite(until) && AreaTime(player) >= until))
            return false;
        return admission.Family switch
        {
            SummonReplacementFamily.Golem => player.Golems.All.GetValueOrDefault(old.Id) == old,
            SummonReplacementFamily.Summon => player.Summons.Fighters.GetValueOrDefault(old.Id) == old,
            _ => false,
        };
    }

    static void TransferIncomingReplacementStateLocked(Player player, GolemState.Golem oldGolem, GolemState.Golem replacement, double now)
    {
        var old = oldGolem.Monster;
        var target = replacement.Monster;
        MinionHoldCarry(player, oldGolem, replacement);
        MinionAliveCarry(oldGolem, replacement, now);
        old.Ignites.MoveTo(target.Ignites);
        old.Bleeds.MoveTo(target.Bleeds);
        old.Poisons.MoveTo(target.Poisons);
        old.Ailments.MoveTo(target.Ailments);
        if (AfflictedMinions.TryGetValue(oldGolem, out var affliction))
        {
            AfflictedMinions.Remove(oldGolem);
            AfflictedMinions.Add(replacement, affliction);
            player.Area.Buffs.Clear(oldGolem.Id, AfflictionDamageBuff, player.Id);
            player.Area.Buffs.Set(replacement.Id, new(AfflictionDamageBuff, player.Id));
        }
        if (MinionLifeLeeches.TryGetValue(oldGolem, out var leech))
            MinionLifeLeeches.Add(replacement, leech);
        if (MinionShieldLeeches.TryGetValue(oldGolem, out var shieldLeech))
            MinionShieldLeeches.Add(replacement, shieldLeech);
        if (MinionFortification.TryGetValue(oldGolem, out var fortification))
        {
            fortification.PresentedRevision = -1;
            MinionFortification.Add(replacement, fortification);
        }

        target.ReceivedActionFactor = old.ReceivedActionFactor;
        target.ReceivedActionUntil = old.ReceivedActionUntil;
        target.ReceivedActionFloor = old.ReceivedActionFloor;
        target.RecipientDebuffRate = old.RecipientDebuffRate;
        target.FlinchUntil = old.FlinchUntil;
        target.StunImmuneUntil = old.StunImmuneUntil;
        replacement.OnslaughtUntil = oldGolem.OnslaughtUntil;
        replacement.UnholyMightUntil = oldGolem.UnholyMightUntil;
        if (double.IsFinite(old.BusyUntil) && old.BusyUntil > now) target.BusyUntil = old.BusyUntil;
        if (oldGolem.HolyRegenerationUntil > now)
        {
            replacement.HolyRegenerationSince = oldGolem.HolyRegenerationSince;
            replacement.HolyRegenerationUntil = oldGolem.HolyRegenerationUntil;
            replacement.HolyRegenerationPerSecond = oldGolem.HolyRegenerationPerSecond;
        }
        if (oldGolem.RecallUntil > now)
        {
            replacement.RecallUntil = oldGolem.RecallUntil;
            replacement.RecallRate = oldGolem.RecallRate;
        }
        if (MinionItemEvents.TryGetValue(oldGolem, out var events))
            MinionItemEvents.AddOrUpdate(replacement, events);
        if (MinionRegeneration.TryGetValue(oldGolem, out var windows))
        {
            MinionRegeneration.Remove(oldGolem);
            MinionRegeneration.AddOrUpdate(replacement, windows);
        }
        if (MinionChargeClocks.TryGetValue(oldGolem, out var chargeClocks))
        {
            MinionChargeClocks.Remove(oldGolem);
            MinionChargeClocks.AddOrUpdate(replacement, chargeClocks);
        }
        replacement.BlockedAt = oldGolem.BlockedAt;
        replacement.SuppressedAt = oldGolem.SuppressedAt;
        replacement.LastNonCriticalHitAt = oldGolem.LastNonCriticalHitAt;
        replacement.LastShockedEnemyAt = oldGolem.LastShockedEnemyAt;
        replacement.ItemShockedGroundReadyAt = oldGolem.ItemShockedGroundReadyAt;
        replacement.RecentShockedKills = oldGolem.RecentShockedKills;
        if (GolemBlocks.TryGetValue(oldGolem, out var blocks))
        {
            GolemBlocks.Remove(oldGolem);
            GolemBlocks.Add(replacement, blocks);
        }
        if (GolemFireHits.TryGetValue(oldGolem, out var fireHits))
        {
            GolemFireHits.Remove(oldGolem);
            GolemFireHits.Add(replacement, fireHits);
        }
        if (GolemBlind.TryGetValue(old, out var blind))
        {
            GolemBlind.Remove(old);
            GolemBlind.Add(target, blind);
            player.Area.Buffs.Clear(oldGolem.Id, 179, oldGolem.Id);
            if (blind.LatestOwnedEnd(now) is double blindUntil)
                player.Area.Buffs.Set(replacement.Id, new(179, replacement.Id, U68: Buff.Seconds(blindUntil - now)));
        }
        if (oldGolem.DeathsOathDps > 0 && oldGolem.DeathsOathUntil > now)
        {
            replacement.DeathsOathFrom = oldGolem.DeathsOathFrom;
            replacement.DeathsOathUntil = oldGolem.DeathsOathUntil;
            replacement.DeathsOathDps = oldGolem.DeathsOathDps;
            replacement.DeathsOathCarry = oldGolem.DeathsOathCarry;
            ClearMinionPestilentLocked(player, oldGolem);
            ClearGuardianDeathsOathLocked(player, oldGolem);
            player.Area.Buffs.Set(replacement.Id, new(DeathsOathDebuffRow, replacement.Id,
                U68: Buff.Seconds(replacement.DeathsOathUntil - now)));
        }
    }

    static void RetireReplacementLocked(Player player, SummonReplacementAdmission admission, double now)
    {
        if (admission.Family == SummonReplacementFamily.Golem) RemoveGolemLocked(player, admission.Old, now, reconcileBlessing: false);
        else RemoveSummonLocked(player, admission.Old, now, reconcileBlessing: false);
    }

    public static bool GolemSummonedInPastEightSeconds(Player player, double at)
    {
        double last = player.Golems.LastSummoned;
        return double.IsFinite(last) && at >= last && at - last < 8;
    }

    static double GolemSummonedSecondsRemaining(GolemState.Golem golem, double now) =>
        !golem.Monster.Dead && GolemSummonedInPastEightSeconds(golem, now)
            ? Math.Clamp(8 - Math.Max(0, now - golem.SummonedAt), 0, 8) : 0;

    static void AddGolemStats(Player player, StatMap stats)
    {
        AddSummonCounts(player, stats);
        var (mines, traps) = OwnedCountItemStats.ActivePlacements(player, AreaTime(player));
        stats[Stat.NumberOfActiveMines] = mines;
        stats[Stat.NumberOfActiveTraps] = traps;
        if (player.PlayerLife == 0) return;
        foreach (var (key, value) in player.Golems.OwnerStats)
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
        if (stats.GetValueOrDefault(Stat.DamagePlusPctPerActiveGolem) is int damagePerGolem and not 0)
        {
            int living = player.Golems.All.Values.Count(g => !g.Monster.Dead && g.Monster.Life > 0);
            stats[Stat.DamagePlusPct] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.DamagePlusPct) + (long)damagePerGolem * living);
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object> MinionSaveLocks = new();

    public static void SaveGolems(Player player)
    {
        lock (MinionSaveLocks.GetOrCreateValue(player))
        {
            Dictionary<ushort, PlayerSkillSource> canonical;
            LocalGolemSave[] local;
            string character;
            Guid owner;
            if (!player.Golems.Restored || InTown(player)) return;
            double now = AreaTime(player);
            canonical = PlayerSkillSourcesLocked(player).Where(source => source.Active)
                .GroupBy(source => source.Id).ToDictionary(group => group.Key, group => group.First());
            // Only living golems follow the character: one dead or waiting to be resummoned is lost with the area.
            local = player.Golems.All.Values
                .Where(g => !g.Monster.Dead && g.Monster.Life > 0 && !MinionHeld(player, g))
                .Select(g => new LocalGolemSave(g.Source, g.Definition.Effect, SavedGolem(player, g, now), g.GemSource))
                .ToArray();
            character = CharacterName(player);
            owner = player.VitalsSessionId;
            Saves.Atomically(() => CharacterSaves.ChangeModuleData(character, GolemSaveKey, existing =>
            {
                var inventory = PlayerInventories.Current(character);
                bool LocalCurrent(LocalGolemSave entry)
                {
                    if (entry.GemSource is not { } lease) return true; // A labelled legacy fixture has no lease.
                    if (lease.Retired || lease.Parent is { Retired: true }) return false;
                    if (!canonical.TryGetValue(entry.Skill, out var source)
                        || source.Effect != entry.Effect || source.Identity != lease.Key) return false;
                    if (lease.Parent is not { } marker) return true;
                    if (inventory?.GemActivationWriter(GolemSaveKey, entry.Skill) is not { } writer) return true;
                    return writer.Owner == owner && ReferenceEquals(writer.Marker, marker);
                }
                var eligible = local.Where(LocalCurrent).ToArray();
                var ownedSkills = eligible.Select(entry => entry.Skill).ToHashSet();
                bool ForeignCurrent(GolemState.Saved entry)
                {
                    if (ownedSkills.Contains(entry.Skill) || inventory is null
                        || !canonical.TryGetValue(entry.Skill, out var source)
                        || GolemData.Find(entry.Effect) is not { } definition
                        || source.Effect != definition.Effect
                        || inventory.GemActivationWriter(GolemSaveKey, entry.Skill) is not { } writer
                        || writer.Marker.Retired || writer.Marker.Key != source.Identity
                        || writer.Marker.Key.Effect != definition.Effect)
                        return false;
                    return writer.Owner != owner;
                }
                GolemState.Saved[] durable;
                try { durable = JsonSerializer.Deserialize<GolemState.Saved[]>(existing ?? "[]") ?? []; }
                catch (JsonException) { durable = []; }
                return JsonSerializer.Serialize(eligible.Select(entry => entry.Saved)
                    .Concat(durable.Where(ForeignCurrent)).ToArray());
            }));
        }
    }

    static GolemState.Saved SavedGolem(Player player, GolemState.Golem golem, double now)
    {
        var gem = SupportedSkill(player, golem.Source);
        object? sourceId = gem.SourceGem is not null ? PlayerInventories.GemIdentity(gem.SourceGem) : null;
        var place = sourceId is null ? default : ItemsOf(player).SocketedGemPlaces().FirstOrDefault(p =>
            ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId));
        return new(golem.Definition.Id, golem.Source,
            SavedLifeFraction(golem.Monster),
            0,
            GolemSummonedSecondsRemaining(golem, now), CaptureResources(golem, now),
            Host: gem.WornGrant?.Host ?? (place.ItemId == 0 ? null : place.ItemId),
            Socket: gem.WornGrant?.Socket ?? (place.ItemId == 0 ? null : place.Socket));
    }

    internal static ushort RestoredGolemSource(Player player, GolemState.Saved saved) =>
        RestoredMinionSource(player, saved.Effect, saved.Skill, saved.Host, saved.Socket);

    static void ApplySocketedGolemEquipment(Player player, int effect, Item host, IReadOnlyDictionary<uint, int> local,
        Dictionary<uint, int> own)
    {
        if (host.Mods.Count == 0 || GolemData.Find(SkillsFor(player).EffectId(effect)) is null) return;
        GolemAdd(own, Stat.MinionChanceToTauntOnHitPct, GolemStat(local, Stat.LocalDisplaySocketedGolemChanceToTauntPct));
        GolemAdd(own, Stat.MinionLifeRegenerationRatePerMinutePct,
            GolemStat(local, Stat.LocalDisplaySocketedGolemLifeRegenerationRatePerMinutePct));
        GolemAdd(own, Stat.GolemBuffEffectPlusPct, GolemStat(local, Stat.LocalDisplaySocketedGolemBuffEffectPlusPct));
        GolemAdd(own, Stat.MaximumLifePctToAddAsMaximumEnergyShield,
            GolemStat(local, Stat.LocalDisplaySocketedGolemSkillsMinionsLifePctToAddAsEnergyShield));
        // These display rows are global in Stats.dat (IsLocal = 0) but refer to gems in this exact item.
        var hostMods = PlainItemSum(host, ItemsFor(player).Mods);
        GolemAdd(own, Stat.AttackAndCastSpeedPlusPct,
            hostMods.GetValueOrDefault(Stat.LocalDisplaySocketedGolemAttackAndCastSpeedPlusPct));
        GolemAdd(own, Stat.LocalDisplaySocketedGolemSkillGrantsOnslaughtWhenSummoned,
            hostMods.GetValueOrDefault(Stat.LocalDisplaySocketedGolemSkillGrantsOnslaughtWhenSummoned));
    }

    internal static Task<bool> CastGolem(Player player,
        ushort source, GolemCatalog.Definition definition, (int X, int Y) aim, int recovery, Func<bool> current,
        bool triggered = false, bool atProxy = false, (int X, int Y)? casterAt = null)
    {
        var golemStats = SupportedSkill(player, source).Stats;
        int onslaughtMs = triggered ? 0
            : GolemStat(golemStats, Stat.GainOnslaughtMsOnSkillUse) is > 0 and var gainMs ? gainMs
                : GolemStat(golemStats, Stat.LocalDisplaySocketedGolemSkillGrantsOnslaughtWhenSummoned);
        return RepeatSummonCast(player, source, recovery, current, triggered, async () =>
        {
            uint id = await SpawnGolem(player, source, definition, aim, current: current, atProxy: atProxy, casterAt: casterAt);
            if (id == 0) return false;
            if (onslaughtMs > 0)
            {
                bool present;
                using (ProjectileMutation(player, advance: false))
                    present = current() && player.PlayerLife > 0 && !player.LeavingArea
                        && KillOnslaughtOf(player).Gain(AreaTime(player), onslaughtMs / 1000d)
                        && Marked(player, PlayerStatStep.Onslaught);
                onslaughtMs = 0;
                if (present) await SendKillOnslaught(player);
            }
            return true;
        });
    }

    public static Task<uint> SummonGolem(Player player,
        ushort source, GolemCatalog.Definition definition, (int X, int Y) aim, double life = 1, bool arrival = false,
        Func<bool>? current = null, double summonedSecondsRemaining = 0,
        GolemState.MinionResourceSnapshot? resources = null, bool legacyArrival = false,
        GolemState.Golem? replacingOld = null, GemSourceLifetimes.SourceLifetime? retainedSource = null,
        bool claimActivation = true, bool atProxy = false) =>
        SpawnGolem(player, source, definition, aim, life, arrival, current, summonedSecondsRemaining,
            resources, legacyArrival, replacingOld, retainedSource, claimActivation, atProxy);

    static async Task<uint> SpawnGolem(Player player,
        ushort source, GolemCatalog.Definition definition, (int X, int Y) aim, double life = 1, bool arrival = false,
        Func<bool>? current = null, double summonedSecondsRemaining = 0,
        GolemState.MinionResourceSnapshot? resources = null, bool legacyArrival = false,
        GolemState.Golem? replacingOld = null, GemSourceLifetimes.SourceLifetime? retainedSource = null,
        bool claimActivation = true, bool atProxy = false, (int X, int Y)? casterAt = null)
    {
        string varietyPath = ResolveGolemCosmeticVariety(player, source, definition) ?? definition.Variety;
        if (replacingOld is null && Monsters.Find(varietyPath) is { Supported: true } preVariety)
        {
            var preSupported = SupportedSkill(player, source);
            if (preSupported.Effect == definition.Effect && preSupported.RequirementsMet)
            {
                byte preLevel = (byte)Math.Clamp(GolemStat(preSupported.Stats, Stat.BaseDisplayMinionActorLevel), 1, 100);
                await EnsureMonsterTypeSent(player, preVariety, preLevel);
                if (!CurrentGameWork || player.Closed || player.LeavingArea) return 0;
            }
        }
        double preparedNow;
        SupportedGem supported;
        Dictionary<uint, int> playerStats;
        FreshSummonAdmission? fresh;
        SummonReplacementAdmission? replacement;
        GemSourceLifetimes.SourceLifetime? gemSource;
        using (ProjectileMutation(player, advance: false, phase: "golem replacement preparation"))
        using (new PlayerStatScope(player, fresh: true))
        {
            preparedNow = AreaTime(player);
            supported = SupportedSkill(player, source);
            playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            gemSource = retainedSource ?? (supported.RequirementsMet
                ? CaptureGemSourceLifetimeLocked(player, source, definition.Effect) : null);
            fresh = replacingOld is null
                ? PrepareFreshSummonLocked(player, source, supported, playerStats, gemSource) : null;
            replacement = replacingOld is null ? null
                : PrepareReplacementLocked(player, SummonReplacementFamily.Golem, replacingOld, source,
                    definition.Effect, supported, playerStats, preparedNow);
            if (replacement is not null) gemSource = replacement.GemSource;
            if (replacingOld is not null && replacement is null) return 0;
        }
        if (supported.Effect != definition.Effect || !supported.RequirementsMet
            || !CanHaveMinion(playerStats, OwnedMinionFamily.Golem)
            || gemSource is null || replacingOld is null && fresh is null
            || Monsters.Find(varietyPath) is not { Supported: true } variety) return 0;
        if (!DarkMonarchAllows("Golem", playerStats)) return 0;
        int Own(uint name) => GolemStat(supported.Stats, name);
        int limit = GolemRosterLimit(supported.Stats, playerStats);
        if (limit == 0) return 0;
        byte level = (byte)Math.Clamp(Own(Stat.BaseDisplayMinionActorLevel), 1, 100);
        double remaining = arrival && double.IsFinite(summonedSecondsRemaining)
            ? Math.Clamp(summonedSecondsRemaining, 0, 8) : arrival ? 0 : 8;
        double summonedAt = replacement?.SummonedAt ?? preparedNow - (8 - remaining);
        double freshMeat = !arrival && replacement is null ? FreshMeatSeconds(supported.Stats, double.PositiveInfinity) : 0;
        var probe = new GolemState.Golem(0, null!, definition, source, gemSource)
        {
            GemLevel = supported.Level, Quality = supported.Quality, Own = new(supported.Stats), Player = new(playerStats),
            Limit = limit, SummonedAt = summonedAt, Utility = MinionOfferingStats(player, preparedNow),
            FreshMeatUntil = replacingOld?.FreshMeatUntil ?? (freshMeat > 0 ? preparedNow + freshMeat : 0),
        };
        ApplyMinionRadiantFaith(player, probe, preparedNow);
        var mods = GolemModifiers(player, probe, playerStats, preparedNow);
        var pools = GolemPools.Calculate(Monsters, variety, level, probe, playerStats, mods.Effects);
        uint transportMaximum = pools.Fatal ? 1 : pools.MaximumLife;
        uint maximumEnergyShield = NativeEnergyShield(pools.MaximumEnergyShield);
        uint wireLife = pools.Fatal ? 1 : replacement is { } liveReplacement
            ? Math.Min(liveReplacement.Resources.Life, pools.MaximumLife)
            : resources is { } saved
            ? Math.Min(saved.Life, pools.MaximumLife)
            : (uint)Math.Clamp(pools.MaximumLife * (double.IsFinite(life) ? Math.Clamp(life, 0, 1) : 0),
                0, pools.MaximumLife);
        uint energyShield = replacement is { } liveShield
            ? Math.Min(liveShield.Resources.EnergyShield, maximumEnergyShield)
            : resources is { } savedShield
            ? Math.Min(savedShield.EnergyShield.Current, maximumEnergyShield)
            : legacyArrival ? 0 : maximumEnergyShield;
        if (!pools.Fatal)
        {
            probe.Abilities = GolemAbilities(player, variety, level, probe, playerStats, preparedNow);
            probe.Skills = GolemNativeSkills(player, level, probe.Abilities);
        }
        var at = !arrival && (atProxy || definition.Kind == "Flame" && definition.Special)
            ? aim : NextToPlayer(player, Math.Clamp(variety.ObjectSize - 1, 0, 127));
        var placement = MonsterPlacement.Proposed;
        if (!arrival && Own(Stat.GolemCanSummonedWithinRange) != 0)
        {
            var from = casterAt ?? (atProxy ? aim : player.Walk.Position(preparedNow));
            var landing = RangedGolemLanding(player, from, aim, Own(Stat.GolemSummonDistancePlus),
                Math.Clamp(variety.ObjectSize - 1, -1, 127));
            if (landing is null) return 0;
            at = landing.Value;
            placement = MonsterPlacement.Established;
        }
        uint id = await SpawnPackMonster(0, player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, mods: mods, unrisen: false, extraStats: MinionStats, placement: placement,
            ownedSkills: probe.Skills, ownedMaximumLife: transportMaximum, ownedMaximumEnergyShield: maximumEnergyShield,
            ownedEnergyShield: energyShield,
            damagedLife: wireLife,
            ownedInitialDeath: pools.Fatal,
            ownedCurrent: () => player.PlayerLife > 0 && (current?.Invoke() ?? true)
                && (replacement is { } admission
                    ? SummonReplacementCurrentLocked(player, admission)
                    : fresh is { } captured && FreshSummonCurrentLocked(player, captured, arrival: arrival)),
            owned: (id, m) =>
            {
                double committed = AreaTime(player);
                SummonReplacementResources? committedResources = replacement is null
                    ? null : CaptureReplacementResources(replacement.Old, committed);
                probe.Id = id; probe.Monster = m;
                if (replacement is not null)
                    TransferIncomingReplacementStateLocked(player, replacement.Old, probe, committed);
                if (replacement is not null) RetireReplacementLocked(player, replacement, committed);
                else
                {
                    // A cast replaces a golem of its kind that waits for Liege of the Primordial's resummon.
                    if (claimActivation)
                        foreach (var pending in player.Golems.All.Values.Where(g => g.Monster.Dead && double.IsFinite(g.ReviveAt)
                            && g.Definition.Kind == definition.Kind).ToArray())
                            RemoveGolemLocked(player, pending, committed, reconcileBlessing: false);
                    while (player.Golems.Replacement(definition.Kind, limit) is { } old)
                    {
                        if (!old.Monster.Dead && old.Monster.Life > 0) OwnedMinionDeathEffectsLocked(player, old, committed);
                        RemoveGolemLocked(player, old, committed, reconcileBlessing: false);
                    }
                }
                probe.SummonedAt = replacement?.SummonedAt ?? committed - (8 - remaining);
                if (freshMeat > 0) probe.FreshMeatUntil = committed + freshMeat;
                probe.LastStep = replacement?.LastStep ?? committed;
                probe.ShieldPool.SetMaximum(maximumEnergyShield,
                    refill: committedResources is null && resources is null && !legacyArrival);
                if (committedResources is { } liveResources)
                {
                    probe.Regeneration = SavedLifeRegeneration(liveResources.LifeRegeneration);
                    probe.ShieldPool.Restore(liveResources.EnergyShieldCapture, committed);
                }
                else if (resources is { } savedResources)
                {
                    probe.Regeneration = SavedLifeRegeneration(savedResources.LifeRegeneration);
                    probe.ShieldPool.Restore(savedResources.EnergyShield, committed);
                }
                else if (legacyArrival) probe.ShieldPool.Interrupt(committed);
                m.Mods = mods;
                player.Golems.All.Add(id, probe);
                player.Minions.Add(new(id, m, definition.Id, definition.Kind) { Until = double.PositiveInfinity });
                player.Minions.StatRevision++;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.Golems);   // the active-minion counts
                if (claimActivation && replacement is null && gemSource?.Parent is { } marker)
                    PlayerInventories.Current(CharacterName(player))?.ClaimGemActivation(
                        GolemSaveKey, source, marker, player.VitalsSessionId);
                m.NoRewards = true; m.Aggro = true;
                if (!arrival) player.Golems.LastSummoned = committed;
                player.Golems.RefreshAt = 0;
                if (!pools.Fatal)
                {
                    PresentTransferredGolemDotBuffsLocked(player, probe, committed);
                    TrackMinionRadiantFaith(player, probe);
                }
                if (pools.Fatal) GolemDieLocked(player, probe, committed, emitLife: false, canReform: false);   // its own pools, not a kill
                else ReconcileGuardianBlessingLocked(player);
            });
        if (id == 0) return 0;
        if (!arrival && replacingOld is null && !pools.Fatal)
            await UseParentFlasksOnSummon(player, probe);
        if (!arrival && definition.Kind == "Flame" && definition.Special && !pools.Fatal)
            using (ProjectileMutation(player))
                if (player.Golems.All.TryGetValue(id, out var spawned)) GolemMeteorLocked(player, spawned, AreaTime(player));
        await RefreshGolemBuffs(player);
        SaveGolems(player);
        return id;
    }

    static (int X, int Y)? RangedGolemLanding(Player player, (int X, int Y) from, (int X, int Y) aim,
        int range, int bodySize)
    {
        range = Math.Max(0, range);
        double dx = (double)aim.X - from.X, dy = (double)aim.Y - from.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance > range)
            aim = (from.X + (int)(dx * range / distance), from.Y + (int)(dy * range / distance));

        double rangeSquared = (double)range * range;
        int clearance = Math.Max(0, bodySize);
        var layout = player.Layout;
        bool Floor(int x, int y)
        {
            double xFromCaster = (double)x - from.X, yFromCaster = (double)y - from.Y;
            return xFromCaster * xFromCaster + yFromCaster * yFromCaster <= rangeSquared
                && layout.WalkableFor(x, y, clearance) && !player.Barrier.Contains((x, y));
        }
        var blockers = bodySize < 0 ? [] : player.MonsterPlacementBlockers(0);
        return CollisionEscape.Clear(aim, layout.GridW, layout.GridH, Floor, blockers, clearance)
            ? aim : CollisionEscape.Find(aim, layout.GridW, layout.GridH, Floor, blockers, moverSize: clearance);
    }

    // dies: the body of a summon that ended in play stays for SummonBodySeconds with its life at 0 (RemoveMinionBodiesLocked
    // takes it away); otherwise it is removed at once.
    static void RetireGolemWithDeathEffectsLocked(Player player, GolemState.Golem golem, double now)
    {
        if (!golem.Monster.Dead && golem.Monster.Life > 0)
            OwnedMinionDeathEffectsLocked(player, golem, now);
        RemoveGolemLocked(player, golem, now);
    }

    static void RemoveGolemLocked(Player player, GolemState.Golem golem, double now, bool reconcileBlessing = true) =>
        RemoveGolemBodyLocked(player, golem, now, reconcileBlessing, dies: false);

    static void RemoveGolemBodyLocked(Player player, GolemState.Golem golem, double now, bool reconcileBlessing, bool dies)
    {
        bool shown = golem.Monster.Dead || golem.Monster.Life == 0;
        ClearMinionAfflictionLocked(player, golem);
        ClearMinionPestilentLocked(player, golem);
        ClearGuardianDeathsOathLocked(player, golem);
        ClearGuardianBootEffectsLocked(golem);
        SyncGuardianTyrantResistance(player, golem, 0, now);
        ClearAllyEquipmentEnemyAuras(player, golem.Id);
        ClearSharedMinionAuras(player, golem.Id);
        ClearMinionFlasksLocked(player, golem, now);
        ReconcileLinkedMinionModifiersLocked(player, golem, now, dead: true);
        player.Golems.All.Remove(golem.Id); player.Minions.Remove(golem.Id);
        UntrackMinionRadiantFaith(player, golem);
        player.Minions.StatRevision++;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.Golems);   // the active-minion counts
        MinionLifeLeeches.Remove(golem);
        MinionShieldLeeches.Remove(golem);
        MinionFortification.Remove(golem);
        ClearAscendedDominanceSunderLocked(golem);
        player.Golems.IncomingHits.RemoveAll(hit => ReferenceEquals(hit.Target, golem));
        golem.Pending = null;
        foreach (var hazard in golem.Hazards) if (hazard.Object is uint art)
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(art), null, WorldId: art, RemovesObject: true));
        golem.Hazards.Clear(); golem.Pulses.Clear(); golem.ReviveAt = double.PositiveInfinity;
        golem.Monster.ActionGeneration++; golem.Monster.Dead = true; golem.Monster.Life = 0;
        if (player.Area.Monsters.TryGetValue(golem.Id, out var held) && ReferenceEquals(held, golem.Monster))
        {
            if (dies) SummonBodyDiesLocked(player, golem, shown, now);
            else
            {
                player.Area.Monsters.Remove(golem.Id); player.MinionOrigins.TryRemove(golem.Id, out _);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(golem.Id), "golem removed", golem.Id,
                    Kind: PlayerMinions.OutputKind.Remove, WorldId: golem.Id, RemovesObject: true));
            }
        }
        player.Golems.RefreshAt = 0;
        if (reconcileBlessing) ReconcileGuardianBlessingLocked(player);
    }

    public static async Task GolemsTick(Player player, double now)
    {
        if (!player.Connection.PlayerSent || !CurrentGameWork || player.Closed || player.LeavingArea) return;
        // Golems are suppressed in Town; keep Restored = false so SaveGolems on leaving Town never wipes saved golems.
        if (InTown(player)) return;
        if (!player.Golems.Restored)
        {
            var guard = GolemRestoreGuards.GetOrCreateValue(player.Golems);
            if (guard.Restoring) return;
            guard.Restoring = true;
            try
            {
                GolemState.Saved[] saved;
                try { saved = JsonSerializer.Deserialize<GolemState.Saved[]>(CharacterSaves.ModuleData(CharacterName(player), GolemSaveKey) ?? "[]") ?? []; }
                catch (JsonException) { saved = []; }
                int count = Math.Min(saved.Length, 100);
                bool transientAbort = false;
                for (int i = guard.NextIndex; i < count; i++)
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea) { transientAbort = true; break; }
                    var old = saved[i];
                    if (GolemData.Find(old.Effect) is not { } definition) { guard.NextIndex = i + 1; continue; }
                    ushort source = RestoredGolemSource(player, old);
                    if (source == 0) { guard.NextIndex = i + 1; continue; }
                    // A save from before golems stopped returning by themselves: that golem was dead.
                    if (old.ReviveSeconds > 0) { guard.NextIndex = i + 1; continue; }
                    if (player.PlayerLife == 0) { transientAbort = true; break; }
                    int bodySize = Monsters.Find(definition.Variety) is { } v ? Math.Clamp(v.ObjectSize - 1, 0, 127) : 1;
                    uint restoredId = await SummonGolem(player, source, definition, NextToPlayer(player, bodySize),
                        double.IsFinite(old.Life) ? Math.Clamp(old.Life, 0, 1) : 0, arrival: true,
                        summonedSecondsRemaining: old.SummonedSecondsRemaining, resources: old.Resources,
                        legacyArrival: old.Resources is null);
                    if (restoredId == 0)
                    {
                        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                        {
                            transientAbort = true;
                            break;
                        }
                        var check = SupportedSkill(player, source);
                        if (check.Effect == definition.Effect && check.RequirementsMet
                            && GemSkillInstanceDisabled(player, check.Effect, source, triggered: true) is null
                            && Monsters.Find(definition.Variety) is { Supported: true }
                            && GolemRosterLimit(check.Stats, CharacterPlayerStats(player)) > 0
                            && ++guard.Retries < MaxMinionRestoreRetries)
                        {
                            transientAbort = true;
                            break;
                        }
                    }
                    guard.NextIndex = i + 1;
                    guard.Retries = 0;
                }
                if (!transientAbort && CurrentGameWork && !player.Closed && !player.LeavingArea)
                    player.Golems.Restored = true;
            }
            finally { guard.Restoring = false; }
            if (!player.Golems.Restored) return;
        }
        if (player.Golems.All.Count == 0) return;
        bool changed = false;
        // Deadlines run at the companion cadence, independently of the slower stat-source refresh.
        List<(GolemState.Golem Golem, bool Current)> due;
        // A golem that died is gone, as in the game: its death effects once, then its body falls like a summon's and the
        // skill has to be used again. Only one waiting to be resummoned (a finite ReviveAt) stays, and only while its owner
        // lives: the owner's death cancels it.
        bool ownerAlive = player.PlayerLife > 0;
        foreach (var ended in player.Golems.All.Values.Where(g => (g.Monster.Dead || g.Monster.Life == 0)
            && (!double.IsFinite(g.ReviveAt) || !ownerAlive)).ToArray())
        {
            if (!ended.Monster.Dead) GolemDieLocked(player, ended, now);
            if (double.IsFinite(ended.ReviveAt) && ownerAlive) continue;
            RemoveGolemBodyLocked(player, ended, now, reconcileBlessing: true, dies: true);
            changed = true;
        }
        var dueActors = player.PlayerLife > 0
            ? player.Golems.All.Values.Where(g => g.Monster.Dead && now >= g.ReviveAt).ToArray() : [];
        due = dueActors.Select(golem =>
        {
            bool current = golem.GemSource is null
                || GemSourceLifetimeCurrentLocked(player, golem.Source, golem.Definition.Effect, golem.GemSource);
            RemoveGolemLocked(player, golem, now);
            return (golem, current);
        }).ToList();
        if (due.Count > 0) changed = true;
        foreach (var (dead, current) in due.Where(due => due.Current))
            await SummonGolem(player, dead.Source, dead.Definition,
                NextToPlayer(player, Monsters.Find(dead.Definition.Variety) is { } dv ? Math.Clamp(dv.ObjectSize - 1, 0, 127) : 1),
                retainedSource: dead.GemSource, claimActivation: false);
        if (player.Golems.All.Count == 0)
        {
            if (changed)
            {
                SaveGolems(player);
                await RefreshGolemBuffs(player);
                await PublishMinionOutcomes(player);
            }
            return;
        }
        var rebuild = new List<GolemState.Golem>();
        HashSet<GolemState.Golem>? refreshedGolems = null;
        IReadOnlyDictionary<uint, int>? refreshedPlayerStats = null;
        bool canSkipRefresh = false;
        if (now >= player.Golems.RefreshAt)
        {
            using var scope = new PlayerStatScope(player, fresh: true);
            var playerStats = CharacterPlayerStats(player);
            refreshedPlayerStats = playerStats;
            refreshedGolems = [];
            var sources = GemSkillEffects(player).ToDictionary(g => g.Id, g => g.Effect);
            player.Golems.RefreshAt = now + .5;
            foreach (var golem in player.Golems.All.Values.ToArray())
            {
                if (!sources.TryGetValue(golem.Source, out int effect) || effect != golem.Definition.Effect)
                { RetireGolemWithDeathEffectsLocked(player, golem, now); changed = true; continue; }
                var gem = SupportedSkill(player, golem.Source);
                if (!gem.RequirementsMet || !MinionFamilyAllowed(n => GolemStat(playerStats, n), "Golem"))
                { RetireGolemWithDeathEffectsLocked(player, golem, now); changed = true; continue; }
                golem.Limit = GolemRosterLimit(gem.Stats, playerStats);
                if (golem.Monster.Dead) continue;
                golem.Own = new(gem.Stats); golem.GemLevel = gem.Level; golem.Quality = gem.Quality;
                ApplyMinionRadiantFaith(player, golem, now);
                int level = GolemStat(gem.Stats, Stat.BaseDisplayMinionActorLevel);
                if (level != golem.Monster.Level)
                {
                    rebuild.Add(golem); continue;
                }
                RefreshGolemLocked(player, golem, playerStats, now);
                refreshedGolems.Add(golem);
            }
            int limit = player.Golems.All.Values.Select(g => g.Limit).DefaultIfEmpty(0).Max();
            foreach (var surplus in player.Golems.All.Values.OrderByDescending(g => g.SummonedAt).Skip(limit).ToArray())
            { RetireGolemWithDeathEffectsLocked(player, surplus, now); changed = true; }
            long buffsVersionBefore = player.Golems.Version;
            await RefreshGolemBuffs(player);
            canSkipRefresh = !changed && rebuild.Count == 0 && player.Golems.Version == buffsVersionBefore;
        }
        foreach (var golem in rebuild)
            if (await SummonGolem(player, golem.Source, golem.Definition,
                NextToPlayer(player, LivingCollision.Size(golem.Monster), golem.Id),
                arrival: true, replacingOld: golem) != 0)
                changed = true;
        using (ProjectileMutation(player))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
            using var planning = player.BeginPlanningBlockers(now);
            GolemIncomingContactsLocked(player, now);
            foreach (var golem in player.Golems.All.Values.ToArray())
                GolemStepLocked(player, golem, now, canSkipRefresh ? refreshedPlayerStats : null,
                    refreshed: canSkipRefresh && refreshedGolems!.Contains(golem));
        }
        if (HeldMinionSaveDue(player, golems: true)) changed = true;
        if (changed) SaveGolems(player);
        await PublishMinionOutcomes(player);
    }

    // One synchronous state transition for the normal refresh and direct physical-source retirement. The caller owns
    // Monsters and supplies one fresh player snapshot; only the normal network wrapper publishes that snapshot.
    static (byte[][] Packets, bool Changed) PlanGolemBuffsLocked(Player player, Dictionary<uint, int> playerStats)
    {
        var bytes = new List<byte[]>(); var totals = new Dictionary<uint, int>();
        var alive = player.Golems.All.Values.Where(g => !g.Monster.Dead && g.Monster.Life > 0).ToArray();
        var buffs = new Dictionary<ushort, GolemState.Golem>();
        var changedRecovery = new HashSet<uint>();
        foreach (var g in alive)
        {
            int oldGuard = GolemStat(g.OwnerBuff, Stat.MeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct);
            g.OwnerBuff = [];
            if (player.PlayerLife == 0 || g.Definition.Buff == 0) continue;
            double scale = Math.Max(0, 1 + ((long)GolemCatalog.BuffEffect(g.Definition,
                n => GolemStat(playerStats, n), n => GolemStat(g.Own, n), alive.Length)
                + GolemStat(playerStats, Stat.BuffEffectOnSelfPlusPct)) / 100d);
            foreach (var (source, target) in g.Definition.BuffStats)
                GolemAdd(g.OwnerBuff, target, (int)Math.Floor(GolemStat(g.Own, source) * scale));
            if (g.Definition.Buff == 592 && oldGuard != GolemStat(g.OwnerBuff, Stat.MeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct))
                changedRecovery.Add(g.Id);
            if (!buffs.TryGetValue(g.Definition.Buff, out var best) || g.OwnerBuff.Values.Sum() > best.OwnerBuff.Values.Sum())
                buffs[g.Definition.Buff] = g;
        }
        foreach (var (row, old) in player.Golems.Buffs.ToArray())
            if (!buffs.TryGetValue(row, out var next) || old.Source != next.Id || row == 592 && changedRecovery.Contains(old.Source))
            { player.Area.Buffs.Clear(player.Id, row, old.Source); player.Golems.Buffs.Remove(row); }
        foreach (var (row, g) in buffs)
        {
            if (!player.Golems.Buffs.ContainsKey(row))
            {
                player.Area.Buffs.Set(player.Id, GolemOwnerBuff(row, g));
                player.Golems.Buffs[row] = (g.Id, 1);
            }
            foreach (var (k, v) in g.OwnerBuff) totals[k] = totals.GetValueOrDefault(k) + v;
        }
        GolemAdd(totals, Stat.VirtualTotalNumberOfActiveGolems, alive.Length);
        GolemAdd(totals, Stat.VirtualCurrentNumberOfGolemTypes, alive.Select(g => g.Definition.Kind).Distinct().Count());
        foreach (var family in alive.GroupBy(g => g.Definition.Kind))
            GolemAdd(totals, Stat.Of("current_number_of_" + (family.Key == "Flame" ? "fire" : family.Key.ToLowerInvariant()) + "_golems"), family.Count());
        bool changed = !totals.OrderBy(p => p.Key).SequenceEqual(player.Golems.OwnerStats.OrderBy(p => p.Key));
        if (changed)
        {
            player.Golems.OwnerStats.Clear(); foreach (var entry in totals) player.Golems.OwnerStats.Add(entry.Key, entry.Value);
            player.Golems.Version++; MarkPlayerStats(player, PlayerStatStep.Golems); player.Minions.StatRevision++;
            player.Pools = BuildPoolsFor(player, player.Pools.Level); player.ApplyMovementSpeed();
        }
        return ([.. bytes], changed);
    }

    public static async Task RefreshGolemBuffs(Player player)
    {
        await SendWorldRecords(player, player.Id, () =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return null;
            (byte[][] Packets, bool Changed) plan;
            using (new PlayerStatScope(player, fresh: true))
                plan = PlanGolemBuffsLocked(player, new Dictionary<uint, int>(CharacterPlayerStats(player)));
            if (!plan.Changed) return plan.Packets.Length == 0 ? null : plan.Packets;
            var bytes = new List<byte[]>(plan.Packets);
            // The planner updates OwnerStats, while SkillBuildScope caches immutable character inputs for its
            // lifetime. Project through a new scope so the packet contains the reconciled counts and buffs.
            using (new PlayerStatScope(player, fresh: true))
            {
                bytes.Add(PlayerStatsOffFrames(player));
                bytes.AddRange(PlayerSkillsBatchesIfChanged(player, PlayerSkills(player)));
            }
            return bytes.Count == 0 ? null : [.. bytes];
        });
    }

    public static Buff GolemOwnerBuff(ushort row, GolemState.Golem golem) => new(row, golem.Id,
        Values: row == 592 ? [(uint)GolemStat(golem.OwnerBuff, Stat.MeleeDamageRemovedFromStoneGolemBeforeLifeOrEsPct)] : null,
        U82: row == 592 ? (ushort)0 : null);
}
