using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

public static partial class Game
{
    static int MapFlaskChargeGain(Player player) => MapModsOf(player)?.Get(Stat.MapPlayerChargesGainedPlusPct) ?? 0;

    sealed class MonsterFlaskDrain
    {
        public int HitEpoch;
        public double Expires, NextPulse;
        public int ChargesPerPulse, Pending;

        public bool IsCurrent(Player player) => ChargesPerPulse > 0 && HitEpoch == player.IncomingHitEpoch;

        public void Accrue(double now)
        {
            double through = Math.Min(now, Expires);
            if (NextPulse > through) return;
            int pulses = (int)Math.Floor((through - NextPulse) / 3) + 1;
            Pending = ActorScale.Saturate((long)Pending + (long)ChargesPerPulse * pulses);
            NextPulse += 3.0 * pulses;
        }
    }

    static readonly RuleTable<Player, MonsterFlaskDrain> MonsterFlaskDrains = new();

    static void ApplyMonsterFlaskDrainLocked(Player player, SpawnedMonster source, double now)
    {
        int charges = source.Effects[Stat.DrainXFlaskChargesOverTimeOnHitFor6Seconds];
        if (charges <= 0) return;
        var drain = MonsterFlaskDrains.GetOrCreateValue(player);
        lock (drain)
        {
            bool current = drain.IsCurrent(player);
            if (current) drain.Accrue(now);
            else drain.Pending = 0;
            if (!current || now >= drain.Expires) drain.NextPulse = now + 3;
            drain.HitEpoch = player.IncomingHitEpoch;
            drain.Expires = now + 6;
            drain.ChargesPerPulse = charges;
        }
    }

    static bool MonsterFlaskDrainBlocksGain(Player player, double now)
    {
        if (!MonsterFlaskDrains.TryGetValue(player, out var drain)) return false;
        lock (drain) return drain.IsCurrent(player) && now < drain.Expires;
    }

    static Task AdvanceMonsterFlaskDrain(Player player, double now)
    {
        if (!MonsterFlaskDrains.TryGetValue(player, out var drain) || player.PlayerLife == 0) return Task.CompletedTask;
        lock (drain)
            if (!drain.IsCurrent(player) || (drain.Pending == 0 && (drain.NextPulse > now || drain.NextPulse > drain.Expires)))
                return Task.CompletedTask;
        return ApplyPendingMonsterFlaskDrain(player, drain, now);
    }

    static Task ApplyPendingMonsterFlaskDrain(Player player, MonsterFlaskDrain drain, double now) =>
        ChangeFlaskBar(player, inventory =>
        {
            int debit;
            lock (drain)
            {
                if (!drain.IsCurrent(player) || player.PlayerLife == 0) return null;
                drain.Accrue(now);
                debit = drain.Pending;
                drain.Pending = 0;
            }
            if (debit <= 0) return null;
            var catalog = ItemsFor(player);
            List<InventoryItem> changed = [];
            foreach (var flask in inventory.Items(PlayerInventories.Flask))
                if (flask.Item.Charges > 0 && catalog.ByHash(flask.Item.TypeHash) is { } type
                    && catalog.FlaskChargesOf(type) is not null
                    && inventory.ChangeUnsaved(PlayerInventories.Flask, flask.Id,
                        item => item with { Charges = Math.Max(0, item.Charges - debit) }) is { } updated)
                    changed.Add(updated);
            return ([.. changed.Select(item => item.Id)], changed);
        }, changed => $"0x00c6 flask drain affected {changed.Count} flasks");

    // Apply the flask's area-entry rule before publishing the inventory. An entry reset takes priority over a refill.
    static void SettleAreaEntryFlasks(Player player, PlayerInventories inventory)
    {
        bool refill = LeagueFor(player).Rules.TownRefillsFlasks && (InTown(player) || HideoutCatalog.ByArea(player.Layout.Hash) is not null);
        var catalog = ItemsFor(player);
        int emptied = 0, refilled = 0;
        foreach (var flask in inventory.Items(PlayerInventories.Flask))
        {
            if (catalog.ByHash(flask.Item.TypeHash) is not { } type || catalog.FlaskChargesOf(type) is not { } baseUse) continue;
            var local = ItemModStats.Local(flask.Item, catalog.Mods);
            bool empty = local.GetValueOrDefault(Stat.LocalFlaskLoseAllChargesOnEnteringNewArea) != 0;
            if (empty || refill) player.FlaskChargeCarry.ClearPartial(flask.Id);
            int current = flask.Item.Charges;
            int requested = empty ? 0 : refill ? Math.Max(current, FlaskCharges.Of(baseUse, local).MaxCharges) : current;
            if (requested == current || inventory.ChangeUnsaved(PlayerInventories.Flask, flask.Id,
                item => item with { Charges = requested }) is null) continue;
            if (empty) emptied++; else refilled++;
        }
        if (emptied == 0 && refilled == 0) return;
        inventory.SaveUnsaved();
        Console.WriteLine($"[gateway] {player.Connection.Remote} area entry: {emptied} flasks emptied, {refilled} flasks refilled");
    }

    // A change of the flask bar and its S→C 0xbf as one step under the connection's flask-bar gate: the crit, hit, kill and
    // every-3-seconds gains and the flask uses run on their own tasks, and the client must see their revisions in order,
    // each with the flask's latest charges. `change` makes the change and returns what to send (removed ids and the changed
    // items), or null for nothing.
    readonly record struct FlaskBarChange(
        uint[] Removed,
        List<InventoryItem> Changed,
        List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local)>? FullCandidates = null,
        IReadOnlyDictionary<uint, int>? Stats = null);

    public static Task ChangeFlaskBar(Player player,
        Func<PlayerInventories, (uint[] Removed, List<InventoryItem> Changed)?> change, Func<List<InventoryItem>, string> log,
        bool retainOutput = false) =>
        ChangeFlaskBar(player,
            items => change(items) is { } done ? new FlaskBarChange(done.Removed, done.Changed) : null,
            log, retainOutput);

    static async Task ChangeFlaskBar(Player player,
        Func<PlayerInventories, FlaskBarChange?> change,
        Func<List<InventoryItem>, string> log,
        bool retainOutput)
    {
        await player.FlaskBarGate.WaitAsync();
        try
        {
            byte[] packet;
            string message;
            if (!CurrentGameWork || HardcoreProgressBlocked(player)) return;
            var items = ItemsOf(player);
            var before = items.Items(PlayerInventories.Flask).ToDictionary(i => i.Id);
            var packets = Automation(player).Packets;
            FlaskOutput? previous;
            lock (packets) previous = packets.LastOrDefault();
            var result = change(items);
            var fullTriggers = result?.FullCandidates;
            if (result is { Changed.Count: > 0 } changedResult)
                foreach (var changed in changedResult.Changed)
                    if (before.TryGetValue(changed.Id, out var prevItem) && changed.Item.Charges > prevItem.Item.Charges
                        && ItemsFor(player).ByHash(changed.Item.TypeHash) is { } flaskType
                        && ItemsFor(player).FlaskChargesOf(flaskType) is { } baseCharges)
                    {
                        var local = FlaskLocalStats(player, changed.Item);
                        if (changed.Item.Charges >= FlaskCharges.Of(baseCharges, local).MaxCharges)
                        {
                            player.FlaskChargeCarry.ClearPartial(changed.Id);
                            if (FlaskEnchantments.Matches(local, FlaskEnchantments.Trigger.Full, changed.X, changed.X,
                                active: false))
                                (fullTriggers ??= []).Add((changed, local));
                        }
                    }
            if (fullTriggers is { Count: > 0 })
            {
                if (fullTriggers.Count > 1)
                    fullTriggers.Sort((a, b) => a.Flask.X.CompareTo(b.Flask.X));
                var stats = result?.Stats;
                foreach (var (flask, local) in fullTriggers)
                    QueueFullFlaskIfMatching(player, flask, local, ref stats);
            }
            if (result is not { Changed.Count: > 0 } done) return;
            bool chargesOnly = done.Removed.Length == done.Changed.Count
                && done.Changed.All(c => Array.IndexOf(done.Removed, c.Id) >= 0
                    && before.TryGetValue(c.Id, out var prev)
                    && c.X == prev.X && c.Y == prev.Y
                    && c.Item.Components.Contains("Charges")
                    && (c.Item with { Charges = prev.Item.Charges }) == prev.Item);
            if (chargesOnly)
            {
                var chargeBytes = new List<byte>(done.Changed.Count * 10);
                foreach (var changed in done.Changed)
                    chargeBytes.AddRange(InstanceItems.FlaskCharges(changed.Id, (uint)Math.Max(0, changed.Item.Charges)));
                packet = [.. chargeBytes];
            }
            else
            {
                packet = InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Flask),
                    items.NextRevision(PlayerInventories.Flask), done.Removed, done.Changed);
            }
            message = log(done.Changed);
            if (retainOutput)
            {
                // Withdrawal or publication can move the insertion point while the change queues its effects.
                lock (packets)
                {
                    int after = previous is null ? -1 : packets.FindLastIndex(p => ReferenceEquals(p, previous));
                    packets.Insert(after + 1, new(packet, message));
                }
            }
            else if (player.ProjectileRuntime is { Active: true } session)
            {
                session.Packet(packet, message);
                return;
            }
            if (retainOutput) await PublishFlaskChanges(player);
            else await Send(player, packet, message);
        }
        finally
        {
            player.FlaskBarGate.Release();
        }
    }

    // A use's charges taken from the flask (still in its cell, with enough charges: checked again under the gate, as a
    // gain or another use may have run meanwhile) and sent (S→C 0xbf): the spent flask, or null when there were too few.
    public static Task<InventoryItem?> SpendFlask(Player player,
        InventoryItem flask, Flasks.Flask charges, uint slot, Func<bool>? still = null, Action<InventoryItem>? accepted = null) =>
        CommitFlaskUse(player, flask, charges, slot, still, accepted is null ? null : (item, _) => accepted(item));

    // The current use was priced and evaluated with the old roll. Save the next roll even on a free use.
    // Spending charges for a concoction is not a flask use and never reaches this step.
    static Item DecayFlaskEnchantment(Item used, ItemCatalog catalog)
    {
        for (int i = 0; i < used.Mods.Count; i++)
        {
            var mod = used.Mods[i];
            if (mod.Section != ModSection.Enchant || mod.Values is not [var value, > 0] || value == 0
                || catalog.Mods.ByHash(mod.Hash)?.Stats is not [var bonus, var decay]) continue;
            bool capacity = (bonus.Id, decay.Id) is (Stat.LocalExtraMaxCharges, Stat.LocalFlaskConsumeExtraMaxChargesWhenUsed);
            if (!capacity && (bonus.Id, decay.Id) is not (
                (Stat.LocalFlaskDurationPlusPct, Stat.LocalFlaskConsumeFlaskDurationPlusPctWhenUsed)
                or (Stat.LocalFlaskEffectPlusPct, Stat.LocalFlaskConsumeFlaskEffectPlusPctWhenUsed)
                or (Stat.LocalChargesUsedPlusPct, Stat.LocalFlaskConsumeChargesUsedPlusPctWhenUsed))) continue;

            var mods = used.Mods.ToList();
            int next = value - Math.Sign(value);
            if (next == 0) mods.RemoveAt(i);
            else mods[i] = mod with { Values = [next, mod.Values[1]] };
            var result = used with { Mods = mods };
            if (capacity && catalog.ByHash(used.TypeHash) is { } type && catalog.FlaskChargesOf(type) is { } native)
            {
                int max = FlaskCharges.Of(native, ItemModStats.Local(result, catalog.Mods)).MaxCharges;
                if (result.Charges > max) result = result with { Charges = max };
            }
            return result;
        }
        return used;
    }

    static async Task<InventoryItem?> CommitFlaskUse(Player player, InventoryItem flask, Flasks.Flask charges,
        uint slot, Func<bool>? still, Action<InventoryItem, int>? accepted)
    {
        InventoryItem? spent = null;
        await ChangeFlaskBar(player, items =>
        {
            if (still is not null && !still()) return null;
            bool enough = false;
            int spentCharges = 0;
            if (MagebloodBlocksFlaskUse(player, flask.Item, key => CharacterPlayerStats(player).GetValueOrDefault(key)))
                return null;
            if (IsFlaskSlotBlockedByAffix(slot, key => CharacterPlayerStats(player).GetValueOrDefault(key)))
                return null;
            bool decayed = false;
            var done = items.ChangeUnsaved(PlayerInventories.Flask, flask.Id, i =>
            {
                if (i.Charges < charges.ChargesPerUse) return i;
                enough = true;
                bool consume = accepted is null || FlaskCharges.ShouldConsumeCharges(key => PlayerStat(player, key), AreaRng(player));
                var after = Flasks.Spend(i, charges, consume) ?? i;
                spentCharges = i.Charges - after.Charges;
                var used = DecayFlaskEnchantment(after, ItemsFor(player));
                decayed = !ReferenceEquals(used, after);
                return used;
            });
            // Spent charges wait for the next save, as gained ones do; a changed enchantment is a mod change.
            if (decayed) items.SaveUnsaved();
            if (!enough || done is null) return null;
            spent = done;
            FlaskUsed(player);
            if (accepted is not null)
            {
                double now = AreaTime(player);
                if (player.EntryProtection.End(now, player.Walk.Position(now), action: true) is ushort)
                    player.Area.Buffs.Clear(player.Id, GracePeriod.BuffRow, player.Id);
                accepted(done, spentCharges);
                ApplyEquipmentFlaskUseEffectsLocked(player, now);
                ApplyFlaskUseHinderLocked(player, now);
                if (player.PlayerLife > 0 && player.PlayerLife < player.PlayerMaxLife)
                {
                    var stats = CharacterPlayerStats(player);
                    int Recover(uint key) => stats.GetValueOrDefault(key);
                    int percent = Recover(Stat.RecoverPctMaximumLifeOnFlaskUse);
                    if (percent > 0 && !LifeRecovery.NonLeechBlocked(Recover))
                    {
                        double carry = 0;
                        uint before = player.PlayerLife;
                        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before,
                            player.PlayerMaxLife * (percent / 100d), ref carry);
                        if (player.PlayerLife != before)
                            Automation(player).QueuePacket(new([], $"0x01b1 player life {player.PlayerLife} (on flask use)", FlaskOutputPool.Life));
                    }
                }
            }
            return ([done.Id], [done]);
        }, changed => $"0x00c6 flask {slot}: {changed[0].Item.Charges}/{charges.MaxCharges} charges", retainOutput: accepted is not null);
        if (spent is not null && accepted is null) await EndGracePeriod(player, action: true);
        return spent;
    }

    // Flask charge gains (13-items.md §8b, FlaskCharges): each flask in the bar that `chargesFor` gives something gets it
    // times its gain multiplier (the character's increased flask charges gained, the flask's increased charge recovery),
    // whole charges now and the rest kept, up to its maximum with its mods; the changed flasks in one S→C 0xbf, saved with
    // the next save. The character's stats are only worked out when some flask that is not full gains.
    public static Task GainFlaskCharges(Player player,
        Func<InventoryItem, IReadOnlyDictionary<uint, int>, double> chargesFor, string why) =>
        GainFlaskCharges(player, chargesFor, why, 0);

    static async Task GainFlaskCharges(Player player,
        Func<InventoryItem, IReadOnlyDictionary<uint, int>, double> chargesFor, string why, int killIncrease)
    {
        var catalog = ItemsFor(player);
        IReadOnlyDictionary<uint, int>? character = null;
        List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local, Flasks.Flask Charges, double Gain)>? gaining = null;
        var flasks = Flasks.OrderedBar(ItemsOf(player));
        for (int i = 0; i < flasks.Count; i++)
        {
            var flask = flasks[i];
            if (catalog.ByHash(flask.Item.TypeHash) is not { } type
                || catalog.FlaskChargesOf(type) is not { } baseCharges) continue;
            var local = FlaskLocalStats(player, flask.Item);
            var charges = FlaskCharges.Of(baseCharges, local);
            if (flask.Item.Charges >= charges.MaxCharges
                && !ShouldTriggerFullFlask(player, flask, local, ref character)) continue;
            double gain = chargesFor(flask, local);
            if (gain > 0) (gaining ??= []).Add((flask, local, charges, gain));
        }
        if (gaining is null) return;
        int areaIncrease = ActorScale.Saturate((long)MapFlaskChargeGain(player) + killIncrease);
        await ChangeFlaskBar(player, items =>
        {
            var resolved = PlayerStatValues(player);
            int Get(uint key) => resolved.GetValueOrDefault(key);
            List<InventoryItem> changed = [];
            List<(InventoryItem Flask, IReadOnlyDictionary<uint, int> Local)>? fullCandidates = null;
            var bar = items.Items(PlayerInventories.Flask);
            foreach (var candidate in gaining)
            {
                // A refill, removal or mod change can win the gate after the initial eligibility scan.
                var flask = bar.FirstOrDefault(f => f.Id == candidate.Flask.Id);
                if (flask is null || flask.Item.TypeHash != candidate.Flask.Item.TypeHash) continue;
                var local = candidate.Local;
                var charges = candidate.Charges;
                double gain = candidate.Gain;
                if (!ReferenceEquals(flask.Item.Mods, candidate.Flask.Item.Mods))
                {
                    if (catalog.ByHash(flask.Item.TypeHash) is not { } type
                        || catalog.FlaskChargesOf(type) is not { } basis) continue;
                    local = FlaskLocalStats(player, flask.Item);
                    charges = FlaskCharges.Of(basis, local);
                    gain = chargesFor(flask, local);
                }
                if (gain <= 0 || !CanGainFlaskCharges(player, flask, local, resolved)) continue;
                double scaled = gain * FlaskGainMultiplier(player, flask.Id, local, Get, areaIncrease);
                if (!double.IsFinite(scaled) || scaled <= 0) continue;
                if (flask.Item.Charges >= charges.MaxCharges)
                {
                    if (FlaskEnchantments.Matches(local, FlaskEnchantments.Trigger.Full, flask.X, flask.X,
                        active: false))
                        (fullCandidates ??= []).Add((flask, local));
                    continue;
                }
                int whole = player.FlaskChargeCarry.Take(flask.Id, scaled);
                if (whole > 0 && items.ChangeUnsaved(
                    PlayerInventories.Flask, flask.Id, i => Flasks.Gain(i, charges, whole)) is { } done)
                {
                    changed.Add(done);
                }
            }
            return changed.Count == 0 && fullCandidates is null
                ? null
                : new FlaskBarChange(changed.Count == 0 ? [] : [.. changed.Select(c => c.Id)],
                    changed, fullCandidates, resolved);
        }, changed =>
            $"0x00c6 flasks: {string.Join(", ", changed.Select(c => $"{c.X}: {c.Item.Charges}"))} charges ({why})",
            retainOutput: false);
    }

    const uint ChaliceBlocksCharges = Stat.LocalUniqueOverflowingChaliceFlaskCannotGainFlaskChargesDuringFlaskEffect;
    const uint ChaliceOtherFlaskCharges = Stat.LocalUniqueFlaskChargesGainedPlusPctDuringFlaskEffect;

    static double FlaskGainMultiplier(Player player, uint item, IReadOnlyDictionary<uint, int> local,
        Func<uint, int> character, int areaIncrease)
    {
        int chalice = 0;
        if (player.UtilityFlaskEffects.Any)
        {
            double now = AreaTime(player);
            foreach (var effect in player.UtilityFlaskEffects.All())
                if (effect.Started <= now && effect.Ends > now && effect.ItemId != item)
                    chalice = Math.Max(chalice, effect.LocalStats?.GetValueOrDefault(ChaliceOtherFlaskCharges) ?? 0);
        }
        return FlaskCharges.GainMultiplier(local, character, ActorScale.Saturate((long)areaIncrease + chalice));
    }

    public static bool CanGainFlaskCharges(Player player, InventoryItem flask) =>
        CanGainFlaskCharges(player, flask, null, null);

    internal static bool CanGainFlaskCharges(Player player, InventoryItem flask,
        IReadOnlyDictionary<uint, int>? local, IReadOnlyDictionary<uint, int>? playerStats)
    {
        // "Players cannot gain Flask Charges" (map_players_cannot_gain_flask_charges): a hard block, whatever increases
        // the character's flask charge gain.
        if (MapModsOf(player)?.Get(Stat.MapPlayersCannotGainFlaskCharges) > 0) return false;
        double now = AreaTime(player);
        if (MonsterFlaskDrainBlocksGain(player, now)) return false;
        playerStats ??= PlayerStatValues(player);
        if (playerStats.GetValueOrDefault(Stat.CannotGainFlaskCharges) != 0) return false;
        var activeEffect = player.UtilityFlaskEffects.Of(flask.Id);
        local ??= FlaskLocalStats(player, flask.Item);
        if (local.GetValueOrDefault(ChaliceBlocksCharges) != 0
            && player.UtilityFlaskEffects.HasActiveLocalStat(ChaliceBlocksCharges, now))
            return false;
        if (local.GetValueOrDefault(Stat.LocalUniqueSoulRipperFlaskCannotGainFlaskChargesDuringFlaskEffect) != 0
            && player.UtilityFlaskEffects.HasActiveLocalStat(
                Stat.LocalUniqueSoulRipperFlaskCannotGainFlaskChargesDuringFlaskEffect, now))
            return false;
        bool running = activeEffect is not null && activeEffect.Started <= now && activeEffect.Ends > now;
        bool movedWhileActive = player.FlaskAutomation.MovedChargeBlocks.TryGetValue(flask.Id, out var moved)
            && ReferenceEquals(moved.Instance, player.Instance) && moved.Until > now;
        if (FlaskEnchantments.BlocksGain(local, running || movedWhileActive)) return false;
        var rules = LeagueFor(player).Rules;
        var catalog = ItemsFor(player);
        if (rules.UtilityFlaskChargesWhileActive || catalog.ByHash(flask.Item.TypeHash) is not { } type
            || catalog.UtilityFlaskOf(type) is null) return true;
        bool exception = rules.UtilityFlaskExceptionStat is { } stat && Stats.Key(stat) is uint key
            && playerStats.GetValueOrDefault(key) > 0;
        return LeagueGameplay.CanGainUtilityCharges(!rules.UtilityFlaskChargesWhileActive, running, exception);
    }

    // A kill: 1 / 3.5 / 6 / 11 charges to every flask by the monster's rarity (FlaskCharges.KillCharges), or with
    // Game_FLASK_CHARGES=full every flask full.
    public static Task GainKillCharges(Player player, MonsterRarity rarity, string why) =>
        GainKillCharges(player, rarity, why, 0);

    static int BleedingKillFlaskChargesPct(Player player, bool inflictedBleed) => inflictedBleed
        ? PlayerStatValues(player).GetValueOrDefault(Stat.EnemiesYouBleedGrantFlaskChargesPlusPct) : 0;

    static bool MonsterHasElementalAilmentAtDeath(SpawnedMonster monster, double now) =>
        monster.Ignites.Burning || monster.Ignites.DiedBurning
        || monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0
        || monster.Ailments.Shattered || (monster.FrozenAtDeath ?? monster.Ailments.FrozenAtDeath(now))
        || (monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(now))
        || monster.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0
        || monster.RuleAilments.Magnitude((int)AlternateKind.Brittle, now) > 0
        || monster.RuleAilments.Magnitude((int)AlternateKind.Sap, now) > 0;

    static int MarkedKillFlaskGain(Player player, SpawnedMonster monster)
    {
        bool marked = monster.MarkCastersAtDeath?.Contains(player.Id) == true;
        bool elementalAilment = MonsterHasElementalAilmentAtDeath(monster, ProjectileWorldTime(player));
        bool phantasm = monster.Variety?.Id == PenancePhantasmVariety;
        if (!marked && !elementalAilment && !phantasm) return 0;
        var stats = PlayerStatValues(player);
        long total = (marked ? stats.GetValueOrDefault(Stat.FlaskChargesGainedFromMarkedEnemyPlusPct) : 0L)
            + (elementalAilment ? stats.GetValueOrDefault(Stat.FlaskChargesPlusPctFromEnemiesWithStatusAilments) : 0L)
            + (phantasm ? stats.GetValueOrDefault(Stat.PenanceMarkPhantasmsGrantPctIncreasedFlaskCharges) : 0L);
        return ActorScale.Saturate(total);
    }

    static Task GainKillCharges(Player player, MonsterRarity rarity, string why, int grantedPct, int killIncrease = 0,
        int speciesPct = 0)
    {
        if (FlaskCharges.FullShortcut) return GainFlaskCharges(player, int.MaxValue, why);
        double? killGain = null;
        return GainFlaskCharges(player, (_, _) =>
        {
            if (killGain is double computed) return computed;
            double gain = ScaledKillFlaskCharges(player, rarity, grantedPct, null, speciesPct);
            killGain = gain;
            return gain;
        }, why, killIncrease);
    }

    // A critical strike the player dealt (a hit that landed): each flask with "#% chance to gain a Flask Charge when you deal
    // a Critical Strike" (local_recharge_on_crit_%) rolls for one charge, and the character's chance and sure charges
    // (FlaskCharges.CritSources) go to the first flask that is not full. One cooldown for all of them
    // (FlaskCharges.CritCooldown), looked at before anything else.
    public static async Task GainFlaskChargesOnCrit(Player player)
    {
        double now = AreaTime(player);
        if (!player.FlaskChargeCarry.CritReady(now)) return;
        IReadOnlyDictionary<uint, int>? character = null;
        var bar = CritFlaskBar(player, ref character);
        if (bar.TrueForAll(static f => f.Full && !f.TriggerFull)) return;
        character ??= CharacterPlayerStats(player);
        bool precision;
        precision = AffectingAuras(player).Any(a => a.EffectId == "Precision");
        var gains = FlaskCharges.OnCrit(bar, PlayerFlaskCritSources(player, character, precision), player.FlaskChargeCarry, now, AreaRng(player).Next);
        if (gains.Count > 0)
            await GainFlaskCharges(player, (f, _) => gains.GetValueOrDefault(f.Id), "critical strike");
    }

    // Starts a critical strike's flask charges. A gain that has not finished is kept for the caller to await after the hit
    // and its kills are settled: a busy flask bar does not hold them up, and a failed gain is not lost.
    static void StartCritFlaskCharges(Player player, ref List<Task>? running)
    {
        if (GainFlaskChargesOnCrit(player) is { IsCompletedSuccessfully: false } gain) (running ??= []).Add(gain);
    }

    static Task AwaitCritFlasksAsync(List<Task>? running, bool unwinding)
    {
        if (running is not { Count: > 0 }) return Task.CompletedTask;
        var all = Task.WhenAll(running);
        return unwinding ? ObserveAsync(all) : all;

        static async Task ObserveAsync(Task task)
        {
            try { await task; }
            catch (Exception ex) { Console.WriteLine($"[gateway] crit flask charge gain failed during unwind: {ex}"); }
        }
    }

    static (int Chance, int Sure) PlayerFlaskCritSources(Player player, IReadOnlyDictionary<uint, int> stats, bool precision)
    {
        var sources = FlaskCharges.CritSources(stats.GetValueOrDefault, precision);
        int frenzyChance = stats.GetValueOrDefault(Stat.GainFlaskChargeOnCritChancePctWhileAtMaximumFrenzyCharges);
        if (frenzyChance <= 0) return sources;
        const ChargeType type = ChargeType.Frenzy;
        var charges = ChargesOf(player);
        int maximum = charges.Limits(type).Maximum;
        bool converted = stats.GetValueOrDefault(Charges.ConversionFlag(type)) != 0;
        bool countsAsMaximum = stats.GetValueOrDefault(ChargeScaling.CountAsMaximumStat(type)) != 0
            || stats.GetValueOrDefault(ChargeScaling.AllCountAsMaximum) != 0;
        if (maximum > 0 && StandardChargesAtMaximum(charges.Effective(type), maximum, converted, countsAsMaximum))
            sources.Chance = ActorScale.Saturate((long)sources.Chance + frenzyChance);
        return sources;
    }

    // Field Medicine gives the owner's life flasks a charge when the owner hits an enemy.
    sealed class LifeFlaskHitCooldown
    {
        public GameArea? Area;
        public double ReadyAt;
    }

    static readonly RuleTable<Player, LifeFlaskHitCooldown> LifeFlaskHitCooldowns = new();

    static void TryGainLifeFlaskChargesOnEnemyHitLocked(Player player, double now,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (playerStats.GetValueOrDefault(Stat.LifeFlasksGainAChargeOnHitOncePerSecond) <= 0
            || player.PlayerLife == 0 || ItemsOf(player).Items(PlayerInventories.Flask).Count == 0) return;
        var cooldown = LifeFlaskHitCooldowns.GetOrCreateValue(player);
        if (ReferenceEquals(cooldown.Area, player.Area) && now < cooldown.ReadyAt) return;
        cooldown.Area = player.Area;
        cooldown.ReadyAt = now + 1;
        _ = AreaFrames.Start(() => GainLifeFlaskCharges(player, 1, "enemy hit"));
    }

    static Task GainLifeFlaskCharges(Player player, int charges, string reason)
    {
        var catalog = ItemsFor(player);
        return GainFlaskCharges(player, (flask, _) =>
            catalog.ByHash(flask.Item.TypeHash) is { } type && catalog.FlaskOf(type)?.LifePerUse > 0 ? charges : 0, reason);
    }

    // An accepted enemy hit, including a blocked hit: "Gain # Charges when you are Hit by an Enemy" (local_flask_gain_X_charges_when_hit)
    // and "Gain # Flask Charges when you take a Critical Strike" (local_recharge_on_take_crit).
    public static Task GainFlaskChargesWhenHit(Player player) => GainFlaskChargesWhenHit(player, critical: false);

    public static Task GainFlaskChargesWhenHit(Player player, bool critical) =>
        GainFlaskChargesWhenHit(player, 1, critical ? 1 : 0);

    static Task GainFlaskChargesWhenHit(Player player, int hits, int criticalHits)
    {
        // One character roll per received critical hit, shared by every flask in the batch.
        double bonus = 0;
        if (criticalHits > 0)
        {
            var stats = PlayerStatValues(player);
            int amount = stats.GetValueOrDefault(Stat.GainFlaskChargeWhenCritAmount);
            int chance = stats.GetValueOrDefault(Stat.GainFlaskChargeWhenCritPct);
            if (amount > 0 && chance > 0)
                for (int i = 0; i < criticalHits; i++)
                    if (GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) bonus += amount;
        }
        return GainFlaskCharges(player, (_, local) => bonus
            + (double)hits * local.GetValueOrDefault(Stat.LocalFlaskGainXChargesWhenHit)
            + (double)criticalHits * local.GetValueOrDefault(Stat.LocalRechargeOnTakeCrit), "hit");
    }

    // "Flasks gain # charges every 3 seconds" (FlaskCharges.PerThreeSeconds: every flask, utility, life, life on low life,
    // mana), every 3 s of the area's frames (a pause holds them) while the player's updates run.
    static void StartFlaskChargeRegen(Player player, PlayerUpdatesState updates)
    {
        bool Current() => PlayerUpdatesCurrent(player, updates);
        EveryAsPlayer(player, 3000, Current, GainPeriodicFlaskCharges);
        EveryAsPlayer(player, 5000, Current, GainTraitorFlaskCharges,
            () => player.PlayerLife > 0 && PlayerStatValues(player).GetValueOrDefault(Stat.KeystoneOasis) != 0);
        EveryAsPlayer(player, 1000, Current, GainUniqueHitFlaskCharges, () => player.PlayerLife > 0
            && player.RecentEvents.HappenedUntracked(StatConditions.HitUniqueEnemy, AreaTime(player)));
    }

    static Task GainTraitorFlaskCharges(Player player)
    {
        if (player.PlayerLife == 0 || PlayerStatValues(player).GetValueOrDefault(Stat.KeystoneOasis) == 0)
            return Task.CompletedTask;
        int empty = Math.Max(0, 5 - ItemsOf(player).Items(PlayerInventories.Flask).Count);
        return empty > 0 ? GainFlaskCharges(player, empty * 4, "The Traitor") : Task.CompletedTask;
    }

    static Task GainUniqueHitFlaskCharges(Player player)
    {
        int charges = CharacterPlayerStats(player).GetValueOrDefault(Stat.GainFlaskChargesEverySecondIfHitUniqueEnemyRecently);
        return charges > 0 ? GainFlaskCharges(player, charges, "recent unique enemy hit") : Task.CompletedTask;
    }

    internal static Task GainPeriodicFlaskCharges(Player player)
    {
        if (player.PlayerLife == 0) return Task.CompletedTask;
        var character = CharacterPlayerStats(player);
        int alchemist = player.Summons.Fighters.Values.Any(f => f.Definition.Kind == "Spectre"
            && f.Monster.Variety?.Id == "Metadata/Monsters/LeagueAzmeri/SpecialCorpses/FlaskloverHigh"
            && !f.Monster.Dead && f.Monster.Life > 0 && GolemCurrent(player, f)) ? 1 : 0;
        int ryslatha = !player.RecentEvents.Happened(StatConditions.UsedLifeFlask, AreaTime(player))
            ? character.GetValueOrDefault(Stat.LifeFlasksGainXChargesEvery3SecondsIfYouHaveNotUsedALifeFlaskRecently) : 0;
        int Get(uint key) => ActorScale.Saturate((long)character.GetValueOrDefault(key)
            + (key == Stat.LifeFlaskChargesRecoveredPer3Seconds ? (long)alchemist + ryslatha : 0));
        // The periodic life-flask modifier also applies when a character counts as Low Life.
        bool lowLife = Get(Stat.LifeFlaskChargesRecoveredPer3SecondsOnLowLife) != 0 && PlayerIsLowLife(player);
        int inactiveGain = Math.Max(0, Get(Stat.FlasksGainXChargesWhileInactiveEvery3Seconds));
        var catalog = ItemsFor(player);
        IReadOnlyList<InventoryItem> permanent = inactiveGain > 0
            && !UtilityFlasksDisabled(player, character)
            && MagebloodBounds(player, character) is (var left, var right) && (left > 0 || right > 0)
            ? MagebloodFlasks(ItemsOf(player).Items(PlayerInventories.Flask), left, right, catalog) : [];
        double now = AreaTime(player);
        return GainFlaskCharges(player, (f, _) =>
        {
            if (catalog.ByHash(f.Item.TypeHash) is not { } type) return 0;
            double gain = FlaskCharges.PerThreeSeconds(Get, life: catalog.FlaskOf(type)?.LifePerUse > 0,
                mana: catalog.FlaskOf(type)?.ManaPerUse > 0, utility: catalog.UtilityFlaskOf(type) is not null, lowLife);
            if (inactiveGain > 0 && !player.UtilityFlaskEffects.ActiveAt(f.Id, now)
                && !player.FlaskEffects.IsActive(f.Id, now) && !permanent.Any(flask => flask.Id == f.Id))
                gain += inactiveGain;
            return gain;
        }, "every 3 seconds");
    }

    // Cinderswallow Urn: the ignited corpses consumed since the last time (NoteCorpseConsumedLocked marks it), as a stat
    // presentation.
    static async Task SendConsumedCorpseCharges(Player player)
    {
        if (Interlocked.Exchange(ref player.IgnitedCorpsesConsumed, 0) is not (int corpses and > 0)) return;
        if (ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] {player.Connection.Remote} {corpses} ignited corpse(s) consumed: "
                + $"flask charges (t={AreaTime(player):0.000})");
        await GainFlaskCharges(player,
            (_, local) => corpses * local.GetValueOrDefault(Stat.LocalFlaskGainXChargesOnConsumingIgnitedCorpse),
            "consumed ignited corpse");
    }

    // A flask put on the flask bar in a hostile area has no charges; in town or hideout it refills when league rules allow.
    internal static Item FlaskWhenEquipped(Player player, Item flask)
    {
        bool safeArea = InTown(player) || HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        int maxCharges = 0;
        bool refill = false;
        if (safeArea && LeagueFor(player).Rules.TownRefillsFlasks
            && ItemsFor(player).ByHash(flask.TypeHash) is { } type
            && ItemsFor(player).FlaskChargesOf(type) is { } baseUse)
        {
            var local = ItemModStats.Local(flask, ItemsFor(player).Mods);
            if (local.GetValueOrDefault(Stat.LocalFlaskLoseAllChargesOnEnteringNewArea) == 0)
            {
                maxCharges = FlaskCharges.Of(baseUse, local).MaxCharges;
                refill = true;
            }
        }
        return FlaskCharges.WhenEquipped(flask, safeArea, maxCharges, refill);
    }

    // A flask put on the flask bar in a hostile area has no charges (FlaskCharges.WhenEquipped); in a town or hideout
    // it refills up to maximum charges when league rules allow and the flask does not empty on area entry.
    public static InventoryItem EmptyIfEquippedInHostileArea(Player player, PlayerInventories items, InventoryItem placed)
    {
        var equipped = FlaskWhenEquipped(player, placed.Item);
        if (equipped.Charges != placed.Item.Charges || !FlaskCharges.FullShortcut && !InTown(player)
            && HideoutCatalog.ByArea(player.Layout.Hash) is null)
            player.FlaskChargeCarry.ClearPartial(placed.Id);
        return equipped == placed.Item ? placed : items.Change(PlayerInventories.Flask, placed.Id, _ => equipped) ?? placed;
    }
}
