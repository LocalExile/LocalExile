using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

public static partial class MapEssences
{
    public enum CorruptionOutcome { Release, Upgrade, Add, Transform }
    public sealed record Corruption(Monolith Monolith, CorruptionOutcome Outcome);

    /// <summary>Vaal Orb's four corruption outcomes. Stability leaves only upgrade and transform.</summary>
    public static Corruption? Corrupt(Monolith monolith, int level, MapMods mods, Random random)
    {
        if (monolith.Stage >= 4 || monolith.Monster != 0 || monolith.Corrupted || monolith.Essences.Count == 0) return null;
        CorruptionOutcome[] outcomes = mods.Get(Stat.MapStableEssenceCorruption) > 0
            ? [CorruptionOutcome.Upgrade, CorruptionOutcome.Transform]
            : [CorruptionOutcome.Release, CorruptionOutcome.Upgrade, CorruptionOutcome.Add, CorruptionOutcome.Transform];
        // The outcome set is documented; equal weights are the replica's distribution (not a client-table weight).
        var outcome = outcomes[random.Next(outcomes.Length)];
        var essences = monolith.Essences.ToList();
        if (outcome == CorruptionOutcome.Upgrade)
            essences = [.. essences.Select(row => MapEssenceCatalog.Find(row) is { } e ? MapEssenceCatalog.Higher(e).Row : row)];
        else if (outcome == CorruptionOutcome.Transform)
            essences = [.. essences.Select(row => MapEssenceCatalog.Find(row) is { } e ? MapEssenceCatalog.Transform(e, random).Row : row)];
        else if (outcome == CorruptionOutcome.Add && MapEssenceCatalog.Additional(level, essences, mods, random) is { } extra)
            essences.Add(extra.Row);
        // Crystal Resonance (3.29; the 3.30 Commensurate Corruption node) replaces the whole list with one of the
        // essences the monster ALREADY had — an original essence, not a transformed one, keeping the original count.
        // That is why it disables the transform-to-corrupted outcome (the farming guides recommend avoiding the node
        // when after corrupted essences): pick from monolith.Essences, before the outcome's upgrade/transform/add, so a
        // group-E essence transformed to the corrupted group F cannot become the one everything is replaced with.
        if (mods.Get(Stat.MapEssenceRemnantConvert) > 0)
            essences = Enumerable.Repeat(monolith.Essences[random.Next(monolith.Essences.Count)], monolith.Essences.Count).ToList();
        return new(monolith with { Corrupted = true, ForcedRelease = outcome == CorruptionOutcome.Release
            && mods.Get(Stat.MapEssenceCorruptionCannotReleaseMonsters) <= 0, Essences = essences }, outcome);
    }

    public static Task<bool> UseItemOn(Player player, byte[] message) =>
        message.Length != InstanceItems.UseItemOnObjectLength
            ? Task.FromResult(false)
            : UseItemOnCore(player, new(InstanceItems.ReadUseItemOnObject(message)));

    public static Task<bool> UseItemTypeOn(Player player, byte[] message) =>
        message.Length < InstanceItems.UseItemTypeOnObjectLength
            ? Task.FromResult(false)
            : UseItemOnCore(player, new(InstanceItems.ReadUseItemTypeOnObject(message)));

    static async Task<bool> UseItemOnCore(Player player, WorldObjectCurrency use)
    {
        if (player.Instance is null || !Areas.TryGetValue(player.Instance, out var area)
            || area.Monoliths?.FirstOrDefault(m => m.Id == use.TargetId) is not { } target) return false;
        string Log(string text) => $"[map-content] essence 0x{use.TargetId:x} <= {use}: {text}";
        await area.Gate.WaitAsync();
        try
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return true;
            var monolith = area.Monoliths![target.Index];
            if (monolith.Id != use.TargetId || player.PlayerLife == 0)
                return await use.Refuse(player, "You cannot use this monolith right now.");
            if (!PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (monolith.X, monolith.Y), 20))
                return await use.Refuse(player, "You are too far from the monolith.");
            if (use.Find(player) is not { } stack)
                return await use.Refuse(player, "The item is unavailable. Carry a Vaal Orb in your inventory.");
            if (ItemsFor(player).ByHash(stack.Used.Item.TypeHash)?.Id != CurrencyEffects.VaalOrb)
                return await use.Refuse(player, "Only a Vaal Orb can corrupt this monolith.");
            int level = Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
            var result = Corrupt(monolith, level, MapModsOf(player) ?? MapMods.None, AreaRng(player));
            if (result is null)
                return await use.Refuse(player, "This monolith has already been corrupted or released.");
            if (use.Pay(player, stack, $"Vaal Orb used on essence monolith 0x{monolith.Id:x}") is not { } notify)
                return await use.Refuse(player, "The item is no longer available.");
            monolith = result.Monolith;
            area.Monoliths[monolith.Index] = monolith;
            area.Dirty.Add(monolith.Index);
            Keep(player, area); // commit shared state before any output or another player's request
            await notify();
            await AwardAchievementItem(player, "CorruptMonolith");
            Console.WriteLine(Log($"corrupted outcome={result.Outcome} essences=[{string.Join(',', monolith.Essences)}]"));
            // Show the corrupted essences first, so a forced release breaks the new list rather than recreating after it.
            var live = LiveAreaPlayer(player, player.Instance);
            if (live is not null)
            {
                await PresentDirty(live, area);
                if (area.Monoliths[monolith.Index].ForcedRelease)
                    await Release(live, area, area.Monoliths[monolith.Index]);
            }
        }
        finally { area.Gate.Release(); }
        return true;
    }

    // Monolith's component update reader (slot 20) is a no-op. Removal and creation can share the same
    // lockstep frame, so reusing the awake crystal's id can replace it before the client retires it. Only
    // the main crystal needs a fresh world id. Its encounter index, previews and minis stay the same.
    static async Task<Monolith?> Recreate(Player player, Area area, Monolith monolith)
    {
        var members = Members(player).ToArray();
        if (members.Length == 0) return null;
        uint oldId = monolith.Id;
        var anchor = members[0];
        if (area.Shown.ContainsKey(oldId) || anchor.Area.Objects.Has(oldId))
        {
            bool sent = false;
            await SendToAreaMembers(members, async member =>
            {
                if (await TrySendWorldRemoval(member, oldId, $"0x02bd remove essence monolith 0x{oldId:x}"))
                    sent = true;
            });
            if (!sent) return null;
            area.Shown.Remove(oldId);
            foreach (var member in members)
            {
                if (Presented.TryGetValue(member, out var shown)) shown.Remove(oldId);
                member.RemoveBlocker(oldId);
            }
            if (Presented.TryGetValue(player, out var callerShown)) callerShown.Remove(oldId);
            player.RemoveBlocker(oldId);
            uint id;
            do id = anchor.TakeObjectId(); while (id == oldId || anchor.Area.Objects.Has(id));
            monolith = monolith with { Id = id };
            area.Monoliths![monolith.Index] = monolith;
            Keep(anchor, area);
        }
        foreach (var member in Members(anchor)) await Present(member, monolith);
        // If nobody could publish the replacement, retry the saved id on the next area tick.
        return area.Shown.ContainsKey(monolith.Id) ? monolith : null;
    }

    // The area gate owns release and its exact reward identity. A paid forced release survives a connection leaving.
    static async Task<bool> Release(Player player, Area area, Monolith monolith)
    {
        // A forced release must break the corrupted crystal, even if its first create was declined.
        if (area.Dirty.Contains(monolith.Index)) return false;
        if (monolith.Stage >= 4 || monolith.Monster != 0 || Monsters.Find(monolith.Variety) is not { Supported: true } variety) return false;
        byte level = (byte)AreaLevel(player);
        var mods = MapEssenceCatalog.Mods(player, variety, level, monolith.Essences, monolith.ForcedMod);
        if (monolith.ForcedRelease && ItemsFor(player).Mods.ById("RemnantOfCorruptionMonsterStats") is { } empowered)
            mods = MonsterModRolls.Create([.. mods.Mods, empowered.Roll(ModSection.Implicit, AreaRng(player))], mods.NameWords, MonsterRarity.Rare, level);
        // Only the rare casts the essences' spells: they go into its kit as specials with the skill's cooldown.
        var essenceKit = EssenceKit(player, variety, level, monolith.Essences, mods);
        RemoveEncasedPreviews(player, monolith);
        // Established: the rare emerges from the crystal's own cell. The monolith's blocker is still registered until
        // the break is presented, so the proposed placement's nearest-clear search would spawn it offset from the crystal.
        MonsterModSet? extraMods = monolith.SpawnEffects is { } effects
            ? new([], [], new MonsterModEffects(effects)) { SpawnAreaStats = monolith.SpawnAreaStats } : null;
        uint monster = await SpawnMonster(player, variety, level, MonsterRarity.Rare,
            monolith.X, monolith.Y, mods: mods, unrisen: false, alone: false, extraKit: essenceKit, extraMods: extraMods,
            placement: MonsterPlacement.Established, owned: (id, _) =>
            {
                // Its summons are kept by each summon spell's own limit (MonsterSummon's Summon.Limit): the new API's
                // summoner cap replaces the feature branch's SpawnedMonster.SummonCap.
                area.Monoliths![monolith.Index] = monolith with { Stage = 4, Monster = id, ForcedRelease = false };
                area.Dirty.Add(monolith.Index);
                ApplyReleaseEffects(player, area, monolith.Index);
                Keep(player, area);
            });
        if (monster == 0) return false;
        // The pack's magic monsters release with the rare: each mini crystal breaks and spawns its monster. Essence
        // modifiers can only appear on rare or unique monsters (the wiki), so the minis are ordinary magic monsters of
        // the pack — no essence mods; the essence reward still drops only from the rare, through Drops.
        var current = area.Monoliths![monolith.Index];
        var minis = current.Minis.ToList();
        for (int i = 0; i < minis.Count; i++)
        {
            var mini = minis[i];
            if (mini.Stage >= 2 || mini.Monster != 0 || Monsters.Find(mini.Variety) is not { Supported: true } mv) continue;
            uint mid = await SpawnMonster(player, mv, level, MonsterRarity.Magic,
                mini.X, mini.Y, unrisen: false, alone: false, placement: MonsterPlacement.Established);
            if (mid != 0) minis[i] = mini with { Stage = 2, Monster = mid };
        }
        area.Monoliths![monolith.Index] = current with { Minis = minis };
        Keep(player, area);
        var pending = MapEssenceCatalog.PendingEffects(monolith.Essences);
        if (pending.Count > 0)
            Console.WriteLine($"[map-content] essence source=0x{monolith.Id:x} monster=0x{monster:x}: unsupported behaviours=[{string.Join(',', pending)}]; ordinary stats and essence rewards remain active");
        foreach (var member in Members(player)) await Present(member, area.Monoliths![monolith.Index], true);
        // The transition showed the release; recreating the object would cut its break short. Kept dirty only if a send failed.
        area.Dirty.Remove(monolith.Index);
        await PresentDirty(player, area);
        return true;
    }

    /// <summary>A transferred essence upgrades an existing type, or adds a type the target does not have.</summary>
    public static Monolith? Inherit(Monolith target, int row)
    {
        if (target.Stage >= 4 || target.Monster != 0 || MapEssenceCatalog.Find(row) is not { } incoming) return null;
        int index = target.Essences.ToList().FindIndex(r => MapEssenceCatalog.Find(r)?.Type == incoming.Type);
        if (index >= 0 && MapEssenceCatalog.Find(target.Essences[index])!.Tier >= incoming.Tier) return null;
        var list = target.Essences.ToList();
        if (index < 0) list.Add(row); else list[index] = row;
        return target with { Essences = list };
    }

    static void ApplyReleaseEffects(Player player, Area area, int index)
    {
        var source = area.Monoliths![index];
        if (source.ReleaseEffectsApplied) return;
        area.Monoliths[index] = source with { ReleaseEffectsApplied = true };
        int chance = MapModsOf(player)?.Get(Stat.MapEssenceReleasingImprisonedMonstersGrantsRandomEssenceToOtherImprisonedMonstersChancePct) ?? 0;
        if (chance <= 0 || source.Essences.Count == 0 || AreaRng(player).Next(100) >= chance) return;
        var candidates = area.Monoliths.Where(m => m.Index != index && m.Stage < 4 && m.Monster == 0 && !m.ForcedRelease)
            .Select(target => source.Essences.Select(row => (Row: row, Changed: Inherit(target, row)))
                .Where(candidate => candidate.Changed is not null).ToArray())
            .Where(choices => choices.Length > 0).ToArray();
        if (candidates.Length == 0) return;
        var choices = candidates[AreaRng(player).Next(candidates.Length)];
        var (row, inherited) = choices[AreaRng(player).Next(choices.Length)];
        var changed = inherited!;
        area.Monoliths[changed.Index] = changed;
        area.Dirty.Add(changed.Index);
        Console.WriteLine($"[map-content] essence adaptation source=0x{source.Id:x} target=0x{changed.Id:x} essence={row}");
    }

    static async Task PresentDirty(Player player, Area area)
    {
        foreach (int index in area.Dirty.ToArray())
            if (await Recreate(player, area, area.Monoliths![index]) is not null)
                area.Dirty.Remove(index);
    }

    public static async Task Tick(Player player, double now)
    {
        if (player.Closed || player.LeavingArea) return;
        // The essence pulses' player debuffs/degen expire on their own timer, and the released rares cast their ready
        // special spells (pulses/grab) alongside their ordinary AI. Runs before the release/dirty work below.
        TickEffects(player);
        TickBuffs(player);
        TickProximityShields(player);
        TickTrail(player);
        TickRunes(player);
        TickOrbBodies(player);
        TickTotems(player);
        TickHorror(player);
        TickHysteriaBurningGround(player);
        await TickGroundZones(player);
        await CastSpecialSpells(player);
        // Crystal Resonance: apply pending inherited essences to the map boss once it exists (it may be held back far
        // from the player until approached); a cheap check, the Monsters scan runs only while something is pending.
        if (Inherited.TryGetValue(player.Instance, out var inh) && inh.Applied < inh.Essences.Count)
            await ApplyBossEssences(player, inh);
        if (!Areas.TryGetValue(player.Instance, out var area)
            || area.Monoliths is null || area.Dirty.Count == 0 && !area.Monoliths.Any(m => m.ForcedRelease && m.Monster == 0)) return;
        await area.Gate.WaitAsync();
        try
        {
            await PresentDirty(player, area);
            foreach (var m in area.Monoliths!.Where(m => m.ForcedRelease && m.Monster == 0).ToArray())
                await Release(player, area, m);
        }
        finally { area.Gate.Release(); }
    }
}
