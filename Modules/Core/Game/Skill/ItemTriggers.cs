using GameServer.Core.World;

public static partial class Game
{
    /// <summary>
    /// Cospri's Malice: "Trigger a Socketed Cold Spell on Melee Critical Strike, with a 0.25 second Cooldown".
    /// Its mod CastSocketedColdSkillsOnCriticalStrikeUnique__1 prints Stats row 4984 (0-based;
    /// Stat.LocalUniqueCastSocketedColdSkillsOnMeleeCriticalStrike = 4985) and grants GrantedEffectsPerLevel 46904 =
    /// SupportUniqueCosprisMaliceColdSpellsCastOnMeleeCriticalStrike, which GemSupports.ItemCandidates already
    /// applies to every compatible gem socketed in the sword, independently of links. Only the release was missing:
    /// the player's own melee critical strike rotates over those spells, one a strike per swinging sword, each paying
    /// and keeping its own cooldown, and the attack carries no support of its own.
    /// </summary>
    public static LinkedTriggerSource[]? CaptureItemCriticalTriggerSource(Player player, ushort skill,
        AttackHand hand = AttackHand.Main)
    {
        uint? mainWeapon = null, offWeapon = null;
        foreach (var (row, item) in ItemsOf(player).EquipmentSnapshot())
        {
            if (row == PlayerInventories.Weapon1 && hand != AttackHand.Off
                && HasModStat(player, item.Item, Stat.LocalUniqueCastSocketedColdSkillsOnMeleeCriticalStrike)
                && !IsInactive(player, item.Id))
                mainWeapon = item.Id;
            else if (row == PlayerInventories.Offhand1 && hand != AttackHand.Main
                && HasModStat(player, item.Item, Stat.LocalUniqueCastSocketedColdSkillsOnMeleeCriticalStrike)
                && !IsInactive(player, item.Id))
                offWeapon = item.Id;
        }
        if (mainWeapon is null && offWeapon is null) return null;
        var gem = SupportedSkill(player, skill);
        if (!SkillsFor(player).IsAttack(gem.Effect) || !SkillsFor(player).IsMelee(gem.Effect)
            || PlacedKind(gem) is not (false, false) || GolemStat(gem.Stats, Stat.IsTotem) != 0)
            return null;
        var mainSpells = mainWeapon is uint m ? CaptureItemTriggeredSpells(player, m, Stat.UniqueCosprisMaliceColdSpellsTriggered) : [];
        var offSpells = offWeapon is uint o ? CaptureItemTriggeredSpells(player, o, Stat.UniqueCosprisMaliceColdSpellsTriggered) : [];
        if (mainSpells.Length == 0 && offSpells.Length == 0) return null;
        if (mainSpells.Length > 0 && offSpells.Length > 0)
            return
            [
                new(skill, gem, mainSpells, player.ProjectileEpoch, CombatLifetime),
                new(skill, gem, offSpells, player.ProjectileEpoch, CombatLifetime),
            ];
        return [new(skill, gem, mainSpells.Length > 0 ? mainSpells : offSpells, player.ProjectileEpoch, CombatLifetime)];
    }

    /// <summary>The executable spells an item's own trigger support releases: every gem in that item it supports,
    /// independently of links (an item support is not in a socket group).</summary>
    static LinkedSpell[] CaptureItemTriggeredSpells(Player player, uint host, Func<GemSupports.Applied, bool> matches) =>
        [.. GemSkillEffects(player).Select(s => new LinkedSpell(s.Id, SupportedSkill(player, s.Id)))
            .Where(s => s.Gem.Host == host && TriggeredSpellExecutable(player, s.Skill, s.Gem) && s.Gem.Supports.Any(matches))];

    static LinkedSpell[] CaptureItemTriggeredSpells(Player player, uint host, uint spellFlag) =>
        CaptureItemTriggeredSpells(player, host, trigger => SupportHas(trigger, spellFlag));

    const string UniqueWeaponTriggerSupport = "UniqueWeaponTrigger";

    static bool IsMoonbenderWarp(WornGrantedSkills.Grant grant) =>
        grant.ModId is "TriggeredLightningWarpUnique__1__" or "TriggeredLightningWarpUnique__1Royale";

    static bool IsMoonbenderGrant(WornGrantedSkills.Grant grant) =>
        IsMoonbenderWarp(grant) || grant.ModId == "LightningWarpSkillUniqueOneHandAxe8";

    internal sealed record WeaponHitTrigger(LinkedTriggerSource Source, int Chance, uint Host, string Family,
        uint SupportFlag, GemSourceLifetimes.SourceLifetime? WornLifetime = null);

    static WeaponHitTrigger[]? CaptureWeaponHitTriggers(Player player, ushort skill, AttackHand hand,
        SkillCatalog.Unarmed weapon, SkillCatalog.Unarmed? secondWeapon = null)
    {
        var first = Capture(hand == AttackHand.Off ? PlayerInventories.Offhand1 : PlayerInventories.Weapon1, weapon);
        var second = secondWeapon is null ? null : Capture(PlayerInventories.Offhand1, secondWeapon);
        if (first is not null && second is not null) return [first, second];
        return (first ?? second) is { } only ? [only] : null;

        WeaponHitTrigger? Capture(byte row, SkillCatalog.Unarmed swinging)
        {
            var local = swinging.LocalSources;
            int mjolner = local?.GetValueOrDefault(Stat.LocalUniqueAttacksCastSocketedLightningSpellsPct) ?? 0;
            int moonbender = local?.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXLightningWarpOnHitWithThisWeapon) ?? 0;
            if (mjolner <= 0 && moonbender <= 0
                || ItemsOf(player).Items(row).FirstOrDefault() is not { } host || IsInactive(player, host.Id))
                return null;

            LinkedTriggerSource Source(LinkedSpell[] spells) =>
                new(skill, SupportedSkill(player, skill), spells, player.ProjectileEpoch, CombatLifetime);
            if (moonbender > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { } grant && grant.Host == host.Id && IsMoonbenderWarp(grant)) is { } warp)
            {
                var gem = SupportedSkill(player, warp.Id);
                if (TriggeredSpellExecutable(player, warp.Id, gem) && gem.Supports.Any(
                        support => support.Effect.Id == UniqueWeaponTriggerSupport
                            && SupportHas(support, Stat.SkillHasTriggerFromUniqueItem)))
                    return new(Source([new(warp.Id, gem)]), 100, host.Id, "Moonbender's Wing",
                        Stat.SkillHasTriggerFromUniqueItem, CaptureGemSourceLifetimeLocked(player, warp));
            }
            if (mjolner <= 0) return null;
            const uint flag = Stat.UniqueMjolnerLightningSpellsTriggered;
            var socketed = CaptureItemTriggeredSpells(player, host.Id, flag);
            return socketed.Length == 0 ? null : new(Source(socketed), mjolner, host.Id, "Mjolner", flag);
        }
    }

    static void ReleaseWeaponHitTriggers(Player player, WeaponHitTrigger[] triggers, SpawnedMonster target, double at)
    {
        if (!target.Hostile || target.Invulnerable) return;
        var session = ProjectilesFor(player);
        foreach (var trigger in triggers)
        {
            var source = trigger.Source;
            if (!session.Active || !LinkedSourceCurrent(player, source)
                || trigger.WornLifetime is { } lifetime && !player.GemSourceLifetimes.IsCurrent(lifetime)
                || !RandomRolls.Chance(trigger.Chance, 100, AreaRng(player))) continue;
            ReleaseLinkedSpell(player, session, source, trigger.Family, target.Walk.Position(at), at,
                trigger.SupportFlag, rotation: (trigger.Host, -1));
        }
    }

    static GemSupports.Applied? BowKillSupport(SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.UniqueBowMinionSpellsTriggered) > 0
            ? gem.Supports.FirstOrDefault(s => SupportHas(s, Stat.UniqueBowMinionSpellsTriggered)) : null;

    internal sealed record SocketedItemTriggerSpell(LinkedSpell Spell, GemSourceLifetimes.SourceLifetime Lifetime);
    internal sealed record BowKillTrigger(SocketedItemTriggerSpell[] Spells, int Chance);

    static BowKillTrigger? CaptureBowKillTrigger(Player player, SkillCatalog.Unarmed? weapon,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        const uint chanceStat = Stat.CastSocketedMinionSkillsOnBowKillPct;
        if (weapon?.ItemClass != "Bow" || playerStats.GetValueOrDefault(chanceStat) <= 0
            || ItemsOf(player).Items(PlayerInventories.Weapon1).FirstOrDefault() is not { } bow
            || IsInactive(player, bow.Id)) return null;
        int chance = PlainItemSum(bow.Item, ItemsFor(player).Mods).GetValueOrDefault(chanceStat);
        if (chance <= 0) return null;

        var spells = CaptureStoredItemSpells(player, bow.Id, s => SupportHas(s, Stat.UniqueBowMinionSpellsTriggered));
        return spells.Length == 0 ? null : new(spells, chance);
    }

    // Each qualifying bow kill checks all of the bow's socketed minion spells in order.
    // Each spell pays and spends its own stored use, so one unavailable spell does not stop the others.
    static void ReleaseBowKillTrigger(Player player, ProjectileSession session, BowKillTrigger trigger,
        SpawnedMonster target, double at)
    {
        if (!target.Hostile || target.Invulnerable || !session.Active
            || !RandomRolls.Chance(trigger.Chance, 100, AreaRng(player))) return;
        var aim = target.Walk.Position(at);
        bool released = false;
        foreach (var spell in trigger.Spells)
            released |= TryReleaseStoredItemSpell(player, session, spell, aim, "Null's Inclination cost");
        if (released) session.Enqueue(() => SendNativeCooldownRefresh(player));
    }

    static SocketedItemTriggerSpell[] CaptureStoredItemSpells(Player player, uint host, Func<GemSupports.Applied, bool> matches)
    {
        return CaptureStoredItemSkills(player, CaptureItemTriggeredSpells(player, host, matches));
    }

    static SocketedItemTriggerSpell[] CaptureStoredItemSkills(Player player, IEnumerable<LinkedSpell> linked)
    {
        List<SocketedItemTriggerSpell> spells = [];
        foreach (var spell in linked)
            if (CaptureGemSourceLifetimeLocked(player, spell.Skill, spell.Gem.Effect) is { } lifetime)
                spells.Add(new(spell, lifetime));
        return [.. spells];
    }

    static bool TryReleaseStoredItemSpell(Player player, ProjectileSession session, SocketedItemTriggerSpell source,
        (int X, int Y) aim, string label, uint targetId = 0)
    {
        using (ProjectileMutation(player, advance: false))
        {
            var (spell, lifetime) = source;
            bool Current() => session.Active && CurrentGameWork && !player.Paused && player.PendingTransfer is null
                && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && GemSourceLifetimeCurrentLocked(player, spell.Skill, spell.Gem.Effect, lifetime)
                && SameTriggerSource(spell.Gem, SupportedSkill(player, spell.Skill));
            if (!Current() || GemSkillInstanceDisabled(player, spell.Gem.Effect, spell.Skill, triggered: true) is not null
                || CooldownForSkill(player, spell.Skill) is not { } cooldown) return false;
            var release = PrepareTriggeredPayload(player, session, spell.Skill, aim, Current, triggerTarget: targetId);
            if (release is null || !TryBeginCooldownUseCore(player, spell.Gem.Effect, cooldown, instant: true, () => { },
                    out var ticket, null, true, null, spell.Skill, Current,
                    reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, spell.Gem.Effect) != true) return false;
            ticket.CommitNativeUse(player, spell.Skill, synchronizeProgress: true);
            release();
            if (ticket.Paid is { } cost && (cost.Mana > 0 || cost.Life > 0))
            {
                session.Enqueue(() => SendSkillCost(player, cost.Life, label));
                if (cost.Mana > 0 && SkillsFor(player).IsAttack(spell.Gem.Effect))
                    RecordPaidBowAttackLocked(player, spell.Skill, spell.Gem, cost.Mana, aim);
            }
            return true;
        }
    }

    static void ReleaseRotatingStoredItemSpell(Player player, ProjectileSession session, uint host,
        SocketedItemTriggerSpell[] spells, string family, (int X, int Y) aim)
    {
        using (ProjectileMutation(player, advance: false))
        {
            if (!session.Active) return;
            var linked = spells.Select(source => source.Spell).ToArray();
            var rotation = LinkedTriggersOf(player).Rotation;
            var key = (host, -1, family);
            int next = rotation.TryGetValue(key, out var previous) && previous.Spells is { } before
                && SameLinkedSpells(before, linked) ? previous.Next : 0;
            string label = family + " cost";
            for (int i = 0; i < spells.Length; i++)
            {
                int index = (next + i) % spells.Length;
                if (!TryReleaseStoredItemSpell(player, session, spells[index], aim, label)) continue;
                rotation[key] = (linked, (index + 1) % spells.Length);
                session.Enqueue(() => SendNativeCooldownRefresh(player));
                return;
            }
        }
    }

    const string FreezingBowSupport = "SupportTriggerSpellOnBowAttackFreezeHit";

    static LinkedTriggerSource? CaptureFreezingBowTrigger(Player player, ushort skill, int enabled)
    {
        if (enabled == 0 || ItemsOf(player).Items(PlayerInventories.Weapon1).FirstOrDefault() is not { } host
            || IsInactive(player, host.Id) || !HasModStat(player, host.Item, Stat.MainHandTriggerSocketedSpellOnFreezingHit))
            return null;
        LinkedSpell[] spells = [.. GemSkillEffects(player).Select(s => new LinkedSpell(s.Id, SupportedSkill(player, s.Id)))
            .Where(s => s.Gem.Host == host.Id && TriggeredSpellExecutable(player, s.Skill, s.Gem)
                && s.Gem.Supports.Any(support => support.Effect.Id == FreezingBowSupport
                    && SupportHas(support, Stat.SkillHasTriggerFromUniqueItem)))];
        return spells.Length == 0 ? null
            : new(skill, SupportedSkill(player, skill), spells, player.ProjectileEpoch, CombatLifetime);
    }

    static void ReleaseFreezingBowTriggerLocked(Player player, ProjectileSession session, LinkedTriggerSource source,
        (int X, int Y) aim, double at)
    {
        uint host = source.Spells[0].Gem.Host;
        bool BowActive() => ItemsOf(player).Items(PlayerInventories.Weapon1).Any(i => i.Id == host)
            && !IsInactive(player, host);
        if (!session.Active || !LinkedSourceCurrent(player, source) || !BowActive()) return;
        ReleaseLinkedSpell(player, session, source, "Wing of the Wyvern", aim, at, Stat.SkillHasTriggerFromUniqueItem,
            activeTarget: BowActive, rotation: (host, -1), supportEffect: FreezingBowSupport);
    }

    // Called only after attack accuracy, block and critical confirmation, as ReleaseCriticalTrigger is.
    public static bool ReleaseItemCriticalTrigger(Player player, ProjectileSession session, LinkedTriggerSource[]? sources,
        bool critical, bool hostile, (int X, int Y) aim, double at)
    {
        if (!critical || !hostile || sources is null || sources.Length == 0 || !session.Active) return false;
        bool released = false;
        foreach (var source in sources)
        {
            if (!LinkedSourceCurrent(player, source) || !session.Active) continue;
            // The rotation belongs to the item that triggers, not to the attack's own socket group: the same sword keeps
            // its place in the cycle when the melee attack that crits is a different skill.
            released |= ReleaseLinkedSpell(player, session, source, "Cospri", aim, at, Stat.UniqueCosprisMaliceColdSpellsTriggered,
                rotation: (source.Spells[0].Gem.Host, -1));
        }
        return released;
    }
}
