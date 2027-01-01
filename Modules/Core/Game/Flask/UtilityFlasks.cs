using GameServer.Core.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static readonly LootConstant RareAffixIiqPct = new("drop_engine.rare_monster.extra_affix_iiq_pct", 15.0);
    static readonly LootConstant RareAffixIirPct = new("drop_engine.rare_monster.extra_affix_iir_pct", 30.0);

    static int SpendCharacterChargesOnFlaskUse(Player player, ChargeType type, int count, double now)
    {
        var charges = ChargesOf(player);
        return !charges.Converted(type) && now < charges.State.ExpiresAt(type)
            ? charges.Spend(type, count, now) : 0;
    }

    // C→S 0x70 on a utility flask (13-items.md §8a): it spends its charges (S→C 0xbf), puts its buff on the player with
    // its duration (S→C 0x1c1) and its stats count in the pools until the duration ends (UtilityFlasks), with the stats
    // and movement speed sent again at the start and the end. Refused while dead or with too few charges.
    // Reusing this flask replaces its timer; another flask of the same kind keeps its own, strongest effect applies.
    public static async Task<bool> UseUtilityFlaskCore(Player player, uint slot,
        InventoryItem flask, ItemCatalog.BaseType type, UtilityFlasks.Utility utility, FlaskAutomationStep? signal = null)
    {
        var owner = CombatLifetime;
        bool CurrentUse(Flasks.Flask? fullCost = null) => CurrentGameWork && ReferenceEquals(CombatLifetime, owner) && !player.Closed
            && !player.LeavingArea && !player.RageRetired && !player.Paused && player.PlayerLife > 0
            && ItemsOf(player).Items(PlayerInventories.Flask).FirstOrDefault(i => i.Id == flask.Id && i.X == slot) is { } current
            && (signal is null || Automation(player).CanAccept(signal.Value, current.Id))
            && EndSignalCurrent(player, current, signal)
            && (signal?.Trigger != FlaskEnchantments.Trigger.Full || HideoutCatalog.ByArea(player.Layout.Hash) is null
                && (fullCost is null || current.Item.Charges >= fullCost.MaxCharges));
        if (!CurrentUse()) return false;
        // Mageblood: its magic utility flasks are always on and cannot be used (the client enforces the mod; this is the
        // server backstop, emitting S→C 0x0263 ItemErrorItemUnusable 0x04b3 on manual presses as retail does).
        if (MagebloodBlocksFlaskUse(player, flask.Item))
        {
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): refused, Mageblood's magic utility flasks cannot be used");
            if (signal is null)
                await Send(player, InstanceItems.ItemUsed(flask.Item.TypeHash,
                    PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id, result: InstanceItems.ItemErrorItemUnusable),
                    $"0x0263 flask {slot} ({type.Name}) refused: Mageblood (0x04b3)");
            return false;
        }
        // The character's flask stats (passives and gear: increased flask effect, duration and charges used) and the
        // flask's own mods.
        Dictionary<uint, int> character;
        int playerLevel;
        // Keep level and coefficient sources in one use snapshot, including across the asynchronous charge spend.
        playerLevel = player.Pools.Level;
        character = new Dictionary<uint, int>(CharacterPlayerStats(player));
        int Get(uint key) => character.GetValueOrDefault(key);
        if (MagebloodBlocksFlaskUse(player, flask.Item, Get))
        {
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): refused, magic utility flasks cannot be used");
            if (signal is null)
                await Send(player, InstanceItems.ItemUsed(flask.Item.TypeHash,
                    PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id, result: InstanceItems.ItemErrorItemUnusable),
                    $"0x0263 flask {slot} ({type.Name}) refused: Mageblood (0x04b3)");
            return false;
        }
        if (Get(Stat.DisableUtilityFlasks) != 0)
        {
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): refused, utility flasks are disabled");
            return false;
        }
        if (IsFlaskSlotBlockedByAffix((uint)slot, Get))
        {
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): refused, fifth flask slot cannot be used");
            return false;
        }
        var local = ItemModStats.Local(flask.Item, ItemsFor(player).Mods);
        var charges = FlaskCharges.Of(utility.Charges, local, Get);
        if (UtilityFlasks.Refusal(player.PlayerLife == 0, player.UtilityFlaskEffects.Of(flask.Id), flask.Item, charges,
                AreaTime(player)) is { } refused)
        {
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): refused, {refused}");
            return false;
        }
        var (stats, seconds, effectPower, selfChaosRate, flatSelfChaosRate) =
            UtilityFlaskUseFor(player, (byte)slot, flask.Item, utility, local, Get, playerLevel);
        bool gainedSouls = false, vaalSoulCostChanged = false, gainedOnslaught = false, clearHarbingerCurses = false;
        if (FlaskGrounds.OnUse(local).Any(g => g.Kind != FlaskGrounds.Kind.Taunt)) _ = FlaskGroundArt;
        // Payment and installation are one admitted transaction. A reload after the inventory send cannot
        // strand paid charges without their accepted snapshot, deadline, Adjacent edge and presentation.
        if (await CommitFlaskUse(player, flask, charges, slot, () => CurrentUse(charges), (_, spentCharges) =>
        {
            var state = Automation(player);
            if (signal is { } step) state.Accepted(step, flask.Id);
            double now = AreaTime(player);
            if (NamedFlaskRecent(type.Id) is { } recent) player.RecentEvents.Record(recent, now);
            if (Get(Stat.FlasksApplyToYourZombiesAndSpectres) != 0)
                foreach (var minion in FlaskMinions(player, raisedOnly: true))
                    ApplyMinionUtilityFlaskLocked(player, minion, flask, type, utility, local, Get, now);
            FlaskToLinkedTargetsLocked(player, flask.Item, local, utility, Get);
            if (type.Id == "Metadata/Items/Flasks/FlaskUtility6"
                && Get(Stat.QuicksilverFlasksApplyToNearbyAllies) != 0)
                ShareQuicksilverFlaskLocked(player, flask, type, utility, local, Get, now);
            QueueMapFlaskMeteor(player, now, Get(Stat.CreateEnemyMeteorDaemonOnFlaskUsePctChance));
            TriggerTauntingContraptionOnFlaskUseLocked(player, now);
            if (local.GetValueOrDefault(Stat.LocalFlaskInflictFireColdLightningExposureOnNearbyEnemiesOnUse) != 0)
                ExposeNearbyFlaskEnemiesLocked(player, now, Get);
            TryRestoreBrokenWard(player, now, Get(Stat.WardPctChanceToRestoreOnFlaskUse), AreaRng(player));
            if (Get(Stat.CannotBeAffectedByFlasks) == 0) ProtectFlaskMovementDebuffsLocked(player, local, now);
            RemoveFlaskMovementDebuffsLocked(player, Get(Stat.RemoveMaimAndHinderOnFlaskUse));
            if (Get(Stat.CannotBeAffectedByFlasks) != 0)
            {
                TryGrantAlchemistsGenius(player);
                state.Enqueue(new(FlaskEnchantments.Trigger.Adjacent, flask.Id, (byte)slot), signal?.Chain);
                state.QueuePacket(new(InstanceItems.ItemUsed(flask.Item.TypeHash,
                    PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id), $"0x0263 flask {slot} used"));
                return;
            }
            // The "during effect" suffix buffs and the unique flask's own buffs this use sends — one buff instance
            // per row, on the flask's slot with the flask's duration (UtilityFlasks.ShowBuffs), so the effect carries
            // them and EndBuffs removes exactly those. Replica Rumi's own row is flask_petrification, so it is sent once.
            var suffixRows = UtilityFlasks.SuffixBuffRowsFor(local, ItemsFor(player).SuffixBuffRows);
            bool petrifies = local.GetValueOrDefault(Stat.LocalFlaskIsPetrified) != 0;
            if (petrifies) suffixRows = [.. suffixRows, BuffRow("flask_petrification", 614)];
            suffixRows = [.. suffixRows.Concat(UniqueFlaskBuffRows(flask.Item, local)).Distinct()];
            var suffixBuffs = suffixRows.Select(row => (Buff: player.NextBuff++, Row: row)).ToArray();
            var effect = new UtilityFlasks.Active(flask.Id, (byte)slot, type.Name, utility, player.NextBuff++,
                utility.Extra is null ? null : player.NextBuff++, stats, now, now + seconds)
                {
                    SelfChaosDamageLifePctPerMinute = selfChaosRate, SelfChaosDamageFlatPerMinute = flatSelfChaosRate,
                    LocalStats = local, SuffixBuffs = suffixBuffs, EffectPower = effectPower,
                };
            AccrueUtilityFlaskDamage(player, now);
            if (player.UtilityFlaskEffects.Of(flask.Id) is { } previous)
                QueueUtilityFlaskEnd(player, state, previous, "refreshed");
            // Replica Rumi's petrification holds every action from here (SyncFlaskPetrificationLocked in the recompute).
            UtilityFlasks.Start(player, effect, () => RecomputePoolsAndSpeed(player));
            if (local.GetValueOrDefault(Stat.LocalUniqueFlaskVaalSkillSoulCostPlusPctDuringFlaskEffect) != 0)
                MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
            gainedSouls = ApplyUtilityResourceEffectsLocked(player, local, spentCharges, now, effectPower, Get);
            if (local.GetValueOrDefault(Stat.LocalFlaskConsumesXFrenzyChargesOnUse) is > 0 and var frenzyCost)
            {
                int spentFrenzy = SpendCharacterChargesOnFlaskUse(player, ChargeType.Frenzy, frenzyCost, now);
                double onslaughtSeconds = (double)spentFrenzy
                    * local.GetValueOrDefault(Stat.LocalFlaskGainXSecondsOfOnslaughtPerFrenzyChargeConsumed);
                gainedOnslaught = KillOnslaughtOf(player).Gain(now, onslaughtSeconds) && Marked(player, PlayerStatStep.Onslaught);
            }
            ApplyConditionalFlaskAilmentProtectionLocked(player, local, now);
            if (local.GetValueOrDefault(Stat.LocalFlaskRemoveCursesOnUse) != 0) clearHarbingerCurses = true;
            if (ApplyFlaskOnUseEffectsLocked(player, local, Get, now))
            {
                MarkPlayerStats(player, PlayerStatStep.Sources);
                RecomputePoolsAndSpeed(player);
            }
            if (UtilityFlasks.RestoreWardAfterPaidUse(player.Ward, name => local.GetValueOrDefault(name), now))
            {
                WardRestoredLocked(player, now);
                if (ServerTrace.Combat)
                    ServerLog.EnqueueDiagnostic($"[gateway] Ward restored on paid {type.Name}: {player.Ward.Current}/{player.Ward.Maximum}");
            }
            if (ServerTrace.Combat)
                ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): {utility.BuffId} for {seconds:0.##} s: " +
                    string.Join(", ", stats.Select(s => $"{s.Stat} {s.Value}")) + $"; walk estimate {player.Walk.Speed:0.##} cells/s");
            state.QueuePacket(new(InstanceItems.ItemUsed(flask.Item.TypeHash,
                PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id), $"0x0263 flask {slot} used"));
            state.QueuePacket(new([], $"0x01c1 player buff: {type.Name} (flask {slot}), {seconds:0.##} s",
                UtilityStart: effect));
            QueueFlaskUseCharges(player, type.Name, local);
            if (EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.FlaskUse) || GameEvents.Combat.Any)
            {
                var used = new ChargeEvent.FlaskUse(flask.Id, "utility");
                EffectRules.Run(player, used);
                GameEvents.RaiseCombat(player, used);
            }
            if (EffectRules.HasCarrierRules(player, ItemCarrier) || EffectRules.HasDuringFlaskWornRules(player))
                MarkPlayerStats(player, PlayerStatStep.Sources);
            MakeFlaskGroundsLocked(player, local, seconds, now, character);
            TryGrantAlchemistsGenius(player);
            if (local.GetValueOrDefault(Stat.LocalUniqueFlaskVaalSkillSoulCostPlusPctDuringFlaskEffect) != 0)
            {
                RefreshVaalSouls(player, onlyWhenChanged: false, freshStats: true);
                vaalSoulCostChanged = true;
            }
            state.StatRevision++;
            state.Enqueue(new(FlaskEnchantments.Trigger.Adjacent, flask.Id, (byte)slot), signal?.Chain);
        }) is null) return false;
        await PublishFlaskChanges(player);
        if (CurrentGameWork && !player.Closed && !player.LeavingArea)
        {
            if (gainedSouls || vaalSoulCostChanged) await SendVaalSouls(player);
            if (gainedOnslaught) await SendKillOnslaught(player);
            if (clearHarbingerCurses) await MapHarbinger.ClearHarbingerPlayerCursesAsync(player);
            await EnemyDebuffsTick(player, AreaTime(player));
        }
        return true;
    }


    static IEnumerable<SpawnedMonster> NearbyFlaskEnemies(Player player, (int X, int Y) at, int radius, double now)
    {
        foreach (var (_, enemy) in player.Area.MonstersNear(at, radius))
            if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, EntranceGrace: false, WorldHidden: false }
                && Dist(enemy.Walk.Position(now), at) <= radius)
                yield return enemy;
    }

    static void ExposeNearbyFlaskEnemiesLocked(Player player, double now, Func<uint, int> get)
    {
        var at = player.Walk.Position(now);
        var magnitudes = ExposureTypes.Select(type => InflictedExposure(get, type, DefaultExposure)).ToArray();
        foreach (var enemy in NearbyFlaskEnemies(player, at, Slayer.NearbyRadius, now))
        {
            if (enemy.Effects[Stat.ImmuneToExposure] != 0) continue;
            for (int i = 0; i < magnitudes.Length; i++)
                if (magnitudes[i] < 0)
                    Expose(enemy, i, magnitudes[i], now);
        }
    }

    /// <summary>What one use of a utility flask applies, from the character's stats <paramref name="get"/>: the effect's
    /// stats and duration, the effect power the on-use recovery and self damage scale with, and the self chaos damage rate.
    /// A use and Alchemist's Genius's rescale of a running effect both come through here, so they take the same inputs
    /// (the adjacent tincture's flask effect, the map's flask effect, the flask's own mods).</summary>
    static UtilityFlaskUse UtilityFlaskUseFor(Player player, byte slot, Item flask, UtilityFlasks.Utility utility,
        IReadOnlyDictionary<uint, int> local, Func<uint, int> get, int playerLevel)
    {
        var flaskCharacter = WithFlaskSlotEffect(player, slot, flask, get);
        double finalMultiplier = MapFlaskEffectMultiplier(player);
        var (stats, seconds) = ItemUtilityFlaskFor(utility, flask, local, flaskCharacter, playerLevel, finalMultiplier);
        int selfChaos = local.GetValueOrDefault(Stat.LocalUniqueFlaskChaosDamagePctOfMaximumLifeToDealPerMinuteWhileHealing);
        int flatSelfChaos = local.GetValueOrDefault(Stat.LocalChaosDamageTakenPerMinuteDuringFlaskEffect);
        double effectPower = FlaskEffectScaling.Multiplier(flaskCharacter, playerLevel,
            local.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct),
            flask.Rarity == ItemRarity.Magic ? flaskCharacter(Stat.MagicUtilityFlaskEffectPlusPct) : 0, finalMultiplier);
        int selfChaosRate = selfChaos > 0 ? UtilityFlasks.Scale(selfChaos, effectPower) : 0;
        int flatSelfChaosRate = flatSelfChaos > 0 ? UtilityFlasks.Scale(flatSelfChaos, effectPower) : 0;
        return new(stats, seconds, effectPower, selfChaosRate, flatSelfChaosRate);
    }

    static Func<uint, int> WithFlaskSlotEffect(Player player, byte slot, Item flask, Func<uint, int> get)
    {
        int adjacent = AdjacentTinctureFlaskEffect(player, slot, get, AreaTime(player));
        int isolated = flask.Rarity == ItemRarity.Magic ? get(Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent) : 0;
        if (isolated != 0 && ItemsOf(player).Items(PlayerInventories.Flask)
            .Any(entry => Math.Abs((int)entry.X - slot) == 1
                && ItemsFor(player).ByHash(entry.Item.TypeHash)?.Class.EndsWith("Flask", StringComparison.Ordinal) == true))
            isolated = 0;
        int bonus = ActorScale.Saturate((long)adjacent + isolated);
        return bonus == 0 ? get : stat => stat == Stat.FlaskEffectPlusPct
            ? ActorScale.Saturate((long)get(stat) + bonus) : get(stat);
    }

    readonly record struct UtilityFlaskUse(IReadOnlyList<UtilityFlasks.Source> Stats, double Seconds, double EffectPower,
        int SelfChaosRate, int FlatSelfChaosRate);

    static string? NamedFlaskRecent(string baseTypeId) => baseTypeId switch
    {
        "Metadata/Items/Flasks/FlaskUtility2" => StatConditions.UsedRubyFlask,
        "Metadata/Items/Flasks/FlaskUtility3" => StatConditions.UsedSapphireFlask,
        "Metadata/Items/Flasks/FlaskUtility4" => StatConditions.UsedTopazFlask,
        "Metadata/Items/Flasks/FlaskUtility7" => StatConditions.UsedAmethystFlask,
        _ => null,
    };

    static readonly (uint Stat, ChargeType Charge)[] ChargesOnFlaskUse =
    [
        (Stat.LocalFlaskGainEnduranceChargesOnUse, ChargeType.Endurance),
        (Stat.LocalFlaskGainFrenzyChargesOnUse, ChargeType.Frenzy),
        (Stat.LocalFlaskGainPowerChargesOnUse, ChargeType.Power),
    ];

    static void QueueFlaskUseCharges(Player player, string name, IReadOnlyDictionary<uint, int> local)
    {
        foreach (var (stat, charge) in ChargesOnFlaskUse)
            if (local.GetValueOrDefault(stat) is > 0 and var count)
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(charge, count, $"{name} on use"));
    }

    // Innate monster IIQ/IIR baselines already represented by ItemDrops.Roll's rarity count ratios
    // (MonsterMagic3 +600%, MonsterRare3 +1400%, MonsterUnique3 +2850%) and RarityChances
    // (MonsterMagic4 +200%, MonsterRare4 +1000%, MonsterUnique4 +1000%).
    static int BaselineMonsterIiq(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 600,
        MonsterRarity.Rare => 1400,
        MonsterRarity.Unique => 2850,
        _ => 0,
    };

    /// <summary>A monster's own increased item rarity by rarity: the rarity mods' +200% (magic) and +1000% (rare, unique)
    /// (Mods MonsterMagic4, MonsterRare4, MonsterUnique4, 3.29.3 client).</summary>
    public static int BaselineMonsterIir(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 200,
        MonsterRarity.Rare => 1000,
        MonsterRarity.Unique => 1000,
        _ => 0,
    };

    // The player's increased rarity of items found (Gold Flask, gear, passives, and Item Rarity Support) multiplied
    // by area and monster/boss rarity (ItemDrops.WithIncreasedRarity). Player IIR uses PoE diminishing returns;
    // innate boss rarity (MonsterDroppedItemRarityPlusPct above the baseline rarity tier) uses soft diminishing
    // returns so Act Bosses (+10,000-15,000% IIR) drop abundant rares and elevated uniques (~3-4.5x) without
    // turning half their drops into uniques.
    static void CaptureLootAilmentsAtDeath(SpawnedMonster monster, double now)
    {
        monster.ChilledAtDeath = monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0;
        monster.ShockedAtDeath = monster.Ailments.ShockedAtDeath(now);
        monster.FrozenAtDeath = monster.Ailments.FrozenAtDeath(now);
        monster.MaimedAtDeath = EnemyMaimed(monster, now);
        monster.BleedSourcesAtDeath ??= AilmentOn(monster, AilmentType.Bleed, now)
            ? monster.SourceMarks(InflictedKeys[(int)AilmentType.Bleed])
                .Where(mark => mark.Until > now).Select(mark => mark.Source).ToArray()
            : [];
    }

    static readonly string[] MapAreaEffectiveIiqInputs = ["mods_iiq", "altar_iiq", "appraiser", "zana_final_pct"];
    static readonly string[] MapAreaEffectiveIirInputs = ["mods_iir", "altar_iir", "appraiser", "altar_iiq"];

    /// <summary>The one area quantity and rarity (percent) rule: map mods, Eldritch altars, Meticulous Appraiser (altar
    /// quantity becomes 3 times as much rarity for maps) and the Zana final quantity multiplier. Loot modifiers, map drops
    /// and strongboxes all use this.</summary>
    public static (int Iiq, int Iir) AreaQuantityRarityPct(MapMods? mods, InstanceState? instance) =>
        AreaQuantityRarityPct(null, mods, instance);

    /// <summary>Player-aware overload folding active <c>area</c>-targeted rule grants (<see cref="AreaRuleStats"/>)
    /// into effective area quantity and rarity with zero allocations when no area rule layers are active, then what mods
    /// make of it for the player's loot (<see cref="GameHooks.AreaQuantityRarity"/>).</summary>
    public static (int Iiq, int Iir) AreaQuantityRarityPct(Player? player, MapMods? mods, InstanceState? instance)
    {
        var area = OwnAreaQuantityRarityPct(player, mods, instance);
        return player is null ? area : GameHooks.ResolveAreaQuantityRarity(player, area);
    }

    /// <summary>The same before <see cref="GameHooks.AreaQuantityRarity"/>.</summary>
    static (int Iiq, int Iir) OwnAreaQuantityRarityPct(Player? player, MapMods? mods, InstanceState? instance)
    {
        var instanceLoot = LootStateIfAny(instance);
        int altarIiq = instanceLoot?.AltarIiqPct ?? 0;
        int altarIir = instanceLoot?.AltarIirPct ?? 0;
        bool appraiser = (mods?.Get(Stat.MapItemDropQuantityInsteadAppliesToMapItemDropRarityAt3TimesValue) ?? 0) != 0;
        int modsIiq = mods?.Quantity ?? 0, modsIir = mods?.Rarity ?? 0;
        if (player is not null && (HasActiveAreaRuleGrants || (mods is not null && EffectRules.HasAreaTargetGrantsFor(player))))
        {
            var areaStats = AreaRuleStats(player);
            if (areaStats.TryGetValue(Stat.MapItemDropQuantityPlusPct, out int extraIiq))
                modsIiq = ActorScale.Saturate((long)modsIiq + extraIiq);
            if (areaStats.TryGetValue(Stat.MapItemDropRarityPlusPct, out int extraIir))
                modsIir = ActorScale.Saturate((long)modsIir + extraIir);
        }
        int areaIiq = modsIiq + (appraiser ? 0 : altarIiq);
        int areaIir = modsIir + altarIir + (appraiser ? 3 * altarIiq : 0);
        int zanaFinalIiq = mods?.Get(Stat.MapItemDropQuantityPlusPctFinalFromZanaInfluence) ?? 0;
        if (zanaFinalIiq != 0)
            areaIiq = (int)Math.Round(((100.0 + areaIiq) * Math.Max(0, 100 + zanaFinalIiq) / 100.0) - 100.0);
        if (Quantities.HasOverrides)
        {
            int appFlag = appraiser ? 1 : 0;
            areaIiq = (int)Math.Clamp(Quantities.Of("map_area_effective_iiq", areaIiq,
                MapAreaEffectiveIiqInputs, [modsIiq, altarIiq, appFlag, zanaFinalIiq]), int.MinValue, int.MaxValue);
            areaIir = (int)Math.Clamp(Quantities.Of("map_area_effective_iir", areaIir,
                MapAreaEffectiveIirInputs, [modsIir, altarIir, appFlag, altarIiq]), int.MinValue, int.MaxValue);
        }
        return (areaIiq, areaIir);
    }

    /// <summary>Builds the separated 4-bucket <see cref="LootModifiers"/> snapshot (Player, Area, Party, Monster,
    /// Over-level Penalty) for <paramref name="player"/> and optional <paramref name="monster"/>.</summary>
    public static LootModifiers LootModifiersOf(Player player, SpawnedMonster? monster = null, int? areaLevel = null,
        (int X, int Y)? killAt = null)
    {
        var stats = PlayerStatValues(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        bool frozen = monster is not null
            && (monster.Ailments.Shattered || (monster.FrozenAtDeath ?? monster.Ailments.FrozenAtDeath(ProjectileWorldTime(player))));
        bool shocked = monster is not null
            && (monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(ProjectileWorldTime(player)));
        bool maimed = monster is not null
            && (monster.MaimedAtDeath ?? EnemyMaimed(monster, ProjectileWorldTime(player)));
        int rawPlayerIiq = ActorScale.Saturate((long)Get(Stat.BaseItemFoundQuantityPlusPct) + Get(Stat.ItemFoundQuantityPlusPct)
            + (maimed ? Get(Stat.QuantityOfItemsDroppedByMaimedEnemiesPlusPct) : 0)
            + (monster?.Rarity == MonsterRarity.Normal ? Get(Stat.NormalMonsterDroppedItemQuantityPlusPct) : 0)
            + (frozen ? Get(Stat.KilledMonsterDroppedItemQuantityPlusPctWhenFrozen) : 0));
        int rawPlayerIir = ActorScale.Saturate((long)Get(Stat.BaseItemFoundRarityPlusPct) + Get(Stat.ItemFoundRarityPlusPct)
            + (maimed ? Get(Stat.RarityOfItemsDroppedByMaimedEnemiesPlusPct) : 0)
            + (monster?.Rarity == MonsterRarity.Magic ? Get(Stat.MagicMonsterDroppedItemRarityPlusPct) : 0)
            + (monster?.Rarity == MonsterRarity.Unique ? Get(Stat.UniqueMonsterDroppedItemRarityPlusPct) : 0)
            + (monster?.Rarity is MonsterRarity.Rare or MonsterRarity.Unique ? Get(Stat.RareOrUniqueMonsterDroppedItemRarityPlusPct) : 0)
            + (shocked ? Get(Stat.KilledMonsterDroppedItemRarityPlusPctWhenShocked) : 0)
            + (frozen ? Get(Stat.KilledMonsterDroppedItemRarityPlusPctWhenFrozen) : 0)
            + (monster?.Ailments.Shattered == true ? Get(Stat.KilledMonsterDroppedItemRarityPlusPctWhenShattered) : 0)
            + (shocked || frozen ? Get(Stat.KilledMonsterDroppedItemRarityPlusPctWhenFrozenOrShocked) : 0)
            + KilledByCritItemRarityBonusPct(monster, stats));
        int skillIiq = Math.Max(0, monster?.KilledWithItemQuantityPct ?? 0);
        int skillIir = Math.Max(0, monster?.KilledWithItemRarityPct ?? 0);

        var mapMods = MapModsOf(player);
        var (areaIiq, areaIir) = AreaQuantityRarityPct(player, mapMods, player.Instance);
        int mapDroppedMapsRarity = mapMods?.Get(Stat.MapDroppedMapsRarityPlusPct) ?? 0;

        double monsterIiq = 1.0;
        double monsterIir = 1.0;
        if (monster is not null)
        {
            int rawMonsterIiq = monster.Effects[Stat.MonsterDroppedItemQuantityPlusPct];
            int baseIiq = BaselineMonsterIiq(monster.Rarity);
            double innateIiq = rawMonsterIiq > baseIiq ? (100.0 + rawMonsterIiq) / (100.0 + baseIiq)
                : rawMonsterIiq < 0 ? Math.Max(0.0, 100.0 + rawMonsterIiq) / 100.0 : 1.0;
            // Retail 3.20+ rare monster per-affix reward scaling beyond baseline 2 affixes (+15% IIQ / +30% IIR per extra mod).
            int extraRareMods = monster.Rarity == MonsterRarity.Rare ? Math.Max(0, monster.Mods.AffixCount - 2) : 0;
            double extraMonsterIiq = monster.Effects[Stat.BaseItemFoundQuantityPlusPct]
                + monster.Effects[MapSulphite.EnragedQuantity] / 100.0
                + extraRareMods * RareAffixIiqPct.Value;
            monsterIiq = innateIiq * Math.Max(0.0, 1.0 + extraMonsterIiq / 100.0);

            int rawMonsterIir = monster.Effects[Stat.MonsterDroppedItemRarityPlusPct];
            int baseIir = BaselineMonsterIir(monster.Rarity);
            double innateIir = 1.0;
            if (rawMonsterIir > baseIir)
            {
                double extraPct = ((100.0 + rawMonsterIir) / (100.0 + baseIir) - 1.0) * 100.0;
                double effectiveBossPct = extraPct / (1.0 + extraPct / 450.0);
                innateIir = 1.0 + effectiveBossPct / 100.0;
            }
            else if (rawMonsterIir < 0)
            {
                innateIir = Math.Max(0.0, 100.0 + rawMonsterIir) / 100.0;
            }
            double extraMonsterIir = monster.Effects[Stat.BaseItemFoundRarityPlusPct]
                + monster.Effects[Stat.FromLeagueItemRarityPlusPctPermyriad] / 100.0
                + extraRareMods * RareAffixIirPct.Value;
            monsterIir = innateIir * Math.Max(0.0, 100.0 + extraMonsterIir) / 100.0;
            if (monster.Rarity == MonsterRarity.Unique && mapMods is not null)
            {
                double packSize = Math.Max(0, mapMods.PackSize) / 10000.0;
                monsterIiq *= Math.Max(0, 1 + mapMods.Get(Stat.MapUniqueMonsterItemQuantityPlusPctPermyriadPerPackSize) * packSize);
                monsterIir *= Math.Max(0, 1 + mapMods.Get(Stat.MapUniqueMonsterItemRarityPlusPctPermyriadPerPackSize) * packSize);
            }
        }

        int resolvedAreaLevel = areaLevel ?? (LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed) is > 0 and var al ? al : monster?.Level ?? 0);
        double penalty = resolvedAreaLevel > 0 ? ItemDrops.DropPenaltyMultiplier(player.Pools.Level, resolvedAreaLevel) : 1.0;
        var party = PartyFactorsOf(player, killAt);

        return new LootModifiers(
            RawPlayerIiqPct: rawPlayerIiq,
            RawPlayerIirPct: rawPlayerIir,
            SkillKillIiqPct: skillIiq,
            SkillKillIirPct: skillIir,
            AreaIiqPct: areaIiq,
            AreaIirPct: areaIir,
            MapDroppedMapsRarityPct: mapDroppedMapsRarity,
            PartyQuantityFactor: party.Quantity,
            MonsterIiqFactor: monsterIiq,
            MonsterIirFactor: monsterIir,
            OverlevelPenalty: penalty,
            PartyCurrencyFactor: party.Currency,
            PartyUniqueFactor: party.Unique);
    }

    // The pools and the walk speed again (in the area's frame): after a utility flask effect started or ended, or the
    // equipment changed.
    public static void RecomputePoolsAndSpeed(Player player)
    {
        RefreshRighteousFireProfileLocked(player);
        using (new PlayerStatScope(player, fresh: true))
        {
            if (player.AuraStatsDirty && player.Auras.Count > 0)
                RestampOwnAurasLocked(player, CharacterStatSources(player).Stats);
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeedAt(AreaTime(player));
            player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
            var stats = CharacterPlayerStats(player);
            int Get(uint key) => stats.GetValueOrDefault(key);
            bool wasPhasing = player.Phasing;
            player.Phasing = UtilityFlasks.Phasing(UtilityStats(player, Get));
            if (wasPhasing != player.Phasing) SkillDynamic.MarkChanged(player, SkillDynamicKey.Phasing);
            SyncFlaskSelfShockLocked(player, AreaTime(player), Get);
            player.ElementalAilments.Reconcile(PlayerElementalDefencesAt(player, AreaTime(player), Get));
            SyncFlaskPetrificationLocked(player, AreaTime(player));
            player.ApplyMovementSpeedAt(AreaTime(player));
            EffectRules.Configure(player, Get, RuleSources(player), SkillHasChanceStatFor(player));
        }
    }

    // The already-owned resource writer advances utility deadlines. During Stop/Start there is no writer;
    // the unchanged accepted effect is claimed by the replacement, even if its deadline passed in that gap.
    public static void AdvanceUtilityFlasks(Player player, PlayerUpdatesState updates)
    {
        if (!PlayerUpdatesCurrent(player, updates) || player.LeavingArea
            || !player.UtilityFlaskEffects.Any && !player.AlchemistsGenius.Active && !HasPendingUniqueFlaskEffects(player)
                && player.FlaskAutomation.MovedChargeBlocks.IsEmpty) return;
        bool dead = player.PlayerLife == 0;
        bool disabled = UtilityFlasksDisabled(player);
        double now = updates.Schedule.Now(player);
        var moved = Automation(player).MovedChargeBlocks;
        if (dead) moved.Clear();
        else if (!moved.IsEmpty)
            foreach (var entry in moved)
                if (!ReferenceEquals(entry.Value.Instance, player.Instance) || entry.Value.Until <= now)
                    moved.TryRemove(entry.Key, out _);
        if (!player.UtilityFlaskEffects.Any && !player.AlchemistsGenius.Active && !HasPendingUniqueFlaskEffects(player)) return;
        if (dead || disabled) ClearUtilityFlaskDamage(player, now);
        else AccrueUtilityFlaskDamage(player, now);
        var bar = ItemsOf(player).Items(PlayerInventories.Flask);
        bool Gone(UtilityFlasks.Active effect) => disabled || UtilityFlasks.LeftItsCell(effect, bar);
        bool vaalResetRecompute = false;
        if (!dead && !disabled) AdvanceUtilityFlaskChargesLocked(player, now, Gone);
        if (!dead) AdvanceUtilityFlaskVaalSoulsLocked(player, now, Gone, out vaalResetRecompute);
        var ended = UtilityFlasks.EndDue(player, now, dead, Gone,
            () => RecomputePoolsAndSpeed(player), out _);
        bool geniusEnded = EndAlchemistsGeniusIfDue(player, now, dead);
        AdvanceUniqueUtilityFlaskEffectsLocked(player, now, dead, out bool uniqueRecompute);
        uniqueRecompute |= vaalResetRecompute;
        if (ended.Count == 0 && !geniusEnded && !uniqueRecompute) return;
        if (uniqueRecompute)
            RecomputePoolsAndSpeed(player);
        var state = Automation(player);
        foreach (var effect in ended)
        {
            bool leftCell = UtilityFlasks.LeftItsCell(effect, bar);
            bool triggered = !dead && !disabled && !leftCell;
            if (!dead && leftCell && effect.Ends > now
                && effect.LocalStats?.GetValueOrDefault(FlaskEnchantments.CannotGain) > 0)
                moved[effect.ItemId] = (player.Instance, effect.Ends);
            EndUtilityFlaskLocked(player, state, effect, now,
                dead ? "death" : disabled ? "utility flasks are disabled" : triggered ? "its time is up" : "the flask left its cell", triggered);
        }
        if (ended.Count > 0 && (EffectRules.HasCarrierRules(player, ItemCarrier) || EffectRules.HasDuringFlaskWornRules(player)))
            MarkPlayerStats(player, PlayerStatStep.Sources);
        state.StatRevision++;
    }

    sealed class UtilityFlaskChargeClock
    {
        public double Through = double.NegativeInfinity;
    }
    static readonly RuleTable<Player, UtilityFlaskChargeClock> UtilityFlaskChargeClocks = new();

    static void AdvanceUtilityFlaskChargesLocked(Player player, double now, Func<UtilityFlasks.Active, bool> gone)
    {
        const uint stat = Stat.LocalFlaskGainEnduranceChargePerSecondDuringFlaskEffect;
        if (player.UtilityFlaskEffects.FirstWithLocalStat(stat, effect => !gone(effect)) is not { } active) return;
        var clock = UtilityFlaskChargeClocks.GetOrCreateValue(player);
        // Concurrent copies share the charge rate. The first active source's already-issued seconds cannot be
        // spent again by another copy when the older activation expires.
        double last = Math.Max(active.PeriodicThrough, clock.Through);
        int elapsed = (int)Math.Clamp(Math.Floor(Math.Min(now, Math.BitDecrement(active.Ends)) - last), 0, int.MaxValue);
        if (elapsed == 0) return;
        active.PeriodicThrough = clock.Through = last + elapsed;
        int count = ActorScale.Saturate((long)elapsed * active.LocalStats!.GetValueOrDefault(stat));
        ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Endurance, count, "utility flask periodic effect"));
    }

    static void ShareQuicksilverFlaskLocked(Player player, InventoryItem flask, ItemCatalog.BaseType type,
        UtilityFlasks.Utility utility, IReadOnlyDictionary<uint, int> local, Func<uint, int> character, double now)
    {
        var origin = player.Walk.Position(now);
        var (stats, seconds) = ItemUtilityFlaskFor(utility, flask.Item, local,
            key => key is Stat.FlaskEffectPlusPct or Stat.MagicUtilityFlaskEffectPlusPct ? 0 : character(key),
            finalMultiplier: MapFlaskEffectMultiplier(player));
        foreach (var ally in AreaPlayers(player))
        {
            if (ally != player && (!LinkPeerPresent(player, ally) || ally.PlayerLife == 0)) continue;
            if (ally != player && Dist(ally.Walk.Position(now), origin) <= AuraCatalog.BaseRadius
                && PlayerStat(ally, Stat.CannotBeAffectedByFlasks) == 0)
                ApplyLinkedPeerFlaskLocked(player, ally, utility, stats, seconds, now);
            // Item ids are local to each inventory and start at one. Keep shared Quicksilver in a separate
            // slot so a visitor's flask cannot replace an unrelated effect from the minion's owner.
            var shared = ally == player ? flask : flask with { Id = 0 };
            foreach (var minion in FlaskMinions(ally, raisedOnly: false))
                if (Dist(minion.Monster.Walk.Position(now), origin) <= AuraCatalog.BaseRadius
                    && minion.Monster.Effects[Stat.CannotBeAffectedByFlasks] == 0)
                    ApplyMinionUtilityFlaskLocked(ally, minion, shared, type, utility, local, character, now);
        }
    }

    static bool IsProtectedMagicUtilityEffect(UtilityFlasks.Active effect, IReadOnlyList<InventoryItem> bar, ItemCatalog catalog)
    {
        for (int i = 0; i < bar.Count; i++)
            if (bar[i].Id == effect.ItemId)
                return IsMagicUtilityFlask(bar[i].Item, catalog);
        return false;
    }

    internal static void EndFlaskEffectsOnMonsterHitLocked(Player player, double now)
    {
        const string reason = "removed by a monster hit";
        bool recoveryChanged = player.FlaskEffects.Any
            && FinishRecoveryFlaskEffects(player, player.FlaskEffects.End(_ => true), reason);
        var state = Automation(player);
        if (!player.UtilityFlaskEffects.Any)
        {
            if (recoveryChanged) state.StatRevision++;
            return;
        }

        AccrueUtilityFlaskDamage(player, now);
        bool protectMagic = PlayerStatValues(player).GetValueOrDefault(Stat.MagicUtilityFlasksCannotBeRemoved) != 0;
        var bar = protectMagic ? ItemsOf(player).Items(PlayerInventories.Flask) : null;
        var catalog = protectMagic ? ItemsFor(player) : null;
        var ended = UtilityFlasks.EndDue(player, now, dead: false,
            protectMagic ? effect => !IsProtectedMagicUtilityEffect(effect, bar!, catalog!) : _ => true,
            () => RecomputePoolsAndSpeed(player), out _);
        foreach (var effect in ended) EndUtilityFlaskLocked(player, state, effect, now, reason, triggered: true);
        if (ended.Count > 0 && (EffectRules.HasCarrierRules(player, ItemCarrier) || EffectRules.HasDuringFlaskWornRules(player)))
            MarkPlayerStats(player, PlayerStatStep.Sources);
        if (recoveryChanged || ended.Count > 0) state.StatRevision++;
    }

    internal static void EndOnWardBreakLocked(Player player, double now)
    {
        if (!player.UtilityFlaskEffects.Any) return;
        AccrueUtilityFlaskDamage(player, now);
        bool protectMagic = PlayerStatValues(player).GetValueOrDefault(Stat.MagicUtilityFlasksCannotBeRemoved) != 0;
        var bar = protectMagic ? ItemsOf(player).Items(PlayerInventories.Flask) : null;
        var catalog = protectMagic ? ItemsFor(player) : null;
        bool Breaks(UtilityFlasks.Active effect) =>
            effect.LocalStats?.GetValueOrDefault(Stat.LocalFlaskRemoveEffectWhenWardBreaks) > 0
            && (!protectMagic || !IsProtectedMagicUtilityEffect(effect, bar!, catalog!));
        var ended = UtilityFlasks.EndDue(player, now, dead: false, Breaks,
            () => RecomputePoolsAndSpeed(player), out _);
        if (ended.Count == 0) return;
        var state = Automation(player);
        foreach (var effect in ended) EndUtilityFlaskLocked(player, state, effect, now,
            effect.Ends > now ? "Ward broke" : "its time is up", triggered: true);
        if (EffectRules.HasCarrierRules(player, ItemCarrier) || EffectRules.HasDuringFlaskWornRules(player))
            MarkPlayerStats(player, PlayerStatStep.Sources);
        state.StatRevision++;
    }

    static void EndUtilityFlaskLocked(Player player, FlaskAutomationState state, UtilityFlasks.Active effect,
        double now, string why, bool triggered)
    {
        QueueUtilityFlaskEnd(player, state, effect, why);
        if ((effect.LocalStats?.GetValueOrDefault(
                Stat.LocalUniqueFlaskVaalSkillSoulCostPlusPctDuringFlaskEffect) ?? 0) != 0)
        {
            RefreshVaalSouls(player, onlyWhenChanged: false, freshStats: true);
            UniqueFlaskResourcesFor(player).PendingVaalSoulsPublish = true;
            MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        }
        if (effect.LocalStats is { } local && (local.GetValueOrDefault(Stat.LocalUniqueFlaskShockNearbyEnemiesDuringFlaskEffect) != 0
            || local.GetValueOrDefault(Stat.LocalUniqueFlaskNearbyEnemiesCursedWithLevelXDespairDuringFlaskEffect) != 0
            || local.GetValueOrDefault(Stat.LocalUniqueFlaskNearbyEnemiesCursedWithLevelXVulnerabilityDuringFlaskEffect) != 0))
            PresentNearby(player);
        if (!triggered) return;
        state.Enqueue(new(FlaskEnchantments.Trigger.End, effect.ItemId, effect.Slot, effect.Activation));
        int seconds = effect.LocalStats?.GetValueOrDefault(Stat.LocalFlaskDebilitateNearbyEnemiesForXSecondsWhenFlaskEffectEnds) ?? 0;
        if (seconds <= 0) return;
        const int nearby = 30; // The native description of Vorana's Preparation specifies three metres.
        var at = player.Walk.Position(now);
        foreach (var (id, monster) in player.Area.MonstersNear(at, nearby))
            if (monster.Hostile && !monster.Dead && monster.Life > 0 && Dist(at, monster.Walk.Position(now)) <= nearby)
                ApplyDebilitateLocked(player, id, monster, now, seconds);
    }

    static void QueueUtilityFlaskEnd(Player player, FlaskAutomationState state, UtilityFlasks.Active effect, string why)
    {
        UtilityFlasks.EndBuffs(effect, player);
        Note($"player buff: {effect.Name} (flask {effect.Slot}) effect ends ({why})");
    }

    public static async Task PublishFlaskChanges(Player player)
    {
        var state = Automation(player);
        if (!CurrentGameWork || player.Closed || player.LeavingArea
            || Program.InSendCallback(player) || state.NextPacket() is null && state.StatRevision == state.PresentedStatRevision) return;
        await state.PublishGate.WaitAsync();
        try
        {
            while (true)
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired
                    || state.NextPacket() is not { } output) break;
                bool sent = false;
                byte[][]? Project()
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired
                        || !state.TakePacket(output)) return null;
                    // Pool/reservation output samples current values, never a pre-reload instant snapshot.
                    byte[][] packet = output.Pool switch
                    {
                        FlaskOutputPool.Life => PoolsResent(player),
                        FlaskOutputPool.Mana => WithOwnAuraRecords(player, () => PoolsResent(player)),
                        _ => [output.Packet],
                    };
                    if (output.UtilityStart is { } effect)
                    {
                        var prefix = PlayerStatsOffFrames(player);
                        double now = AreaTime(player);
                        bool live = player.PlayerLife > 0 && effect.Ends > now
                            && player.UtilityFlaskEffects.IsLatest(effect.ItemId, effect.Activation)
                            && ReferenceEquals(player.UtilityFlaskEffects.Of(effect.ItemId), effect);
                        if (live) UtilityFlasks.ShowBuffs(effect with { Started = now }, player, FlaskEffectVisual(player, effect.Slot));
                        packet = [prefix];
                    }
                    sent = true;
                    return packet;
                }
                uint? worldId = output.WorldId ?? (output.Pool != FlaskOutputPool.None || output.UtilityStart is not null ? player.Id : null);
                if (output.CreatesObject)
                    await SendWorldCreate(player, worldId!.Value, () => Project()?.Single(), output.Log);
                else if (output.RemovesObject)
                    await SendWorldRemoval(player, worldId!.Value, output.Log, atGate: () => Project()?.Single());
                else if (worldId is uint id)
                    await SendWorldRecords(player, id, Project, output.Log);
                else await Send(player, [], output.Log, atGate: () =>
                    Project() is { } records ? [.. records.SelectMany(p => p)] : null);
                // A rejected projection leaves the head for the next publisher. Retrying it
                // here cannot make progress until the enclosing send or callback finishes.
                if (!sent && ReferenceEquals(state.NextPacket(), output)) return;
                if (sent && output.Pool == FlaskOutputPool.Mana && CurrentGameWork)
                    await SendPlayerEnergyShield(player);
            }
        }
        finally { state.PublishGate.Release(); }
        long revision;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || state.StatRevision == state.PresentedStatRevision) return;
        revision = state.StatRevision;
        await SendCharacterStats(player, PlayerStatChange.Flasks);
        if (CurrentGameWork && !player.Closed && !player.LeavingArea) state.PresentedStatRevision = Math.Max(state.PresentedStatRevision, revision);
    }
}
