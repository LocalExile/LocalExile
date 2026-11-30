using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static bool EnduranceLossWarcryExecutable(SupportedGem gem) =>
        GolemStat(gem.Stats, Stat.UniqueSocketedWarcryTriggered) != 0
        && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1;

    static void ApplyTrapTriggerHexesLocked(Player player, SpawnedMonster enemy, double now,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        var skills = SkillsFor(player);
        foreach (var skill in GemSkillEffects(player))
        {
            if (skill.Gem == 0 || !CurseCatalog.Hex(skills.EffectId(skill.Effect))) continue;
            var gem = SupportedSkill(player, skill.Id);
            if (gem.RequirementsMet && gem.Stats.GetValueOrDefault(Stat.HexAppliedWhenTrapTriggers) > 0
                && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1)
                ApplyCurseLocked(player, enemy, skill.Id, now, aura: false, gem, playerStats);
        }
    }

    static GemSupports.Applied? GloveCurseTrigger(SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.CastWhenCastCursePct) <= 0 ? null
            : gem.Supports.FirstOrDefault(support => support.Effect.Id == "SupportUniqueCastCurseOnCurse");

    static void TriggerGloveCurses(Player player, ushort sourceSkill, (int X, int Y) aim, uint target, Func<bool> current)
    {
        var gloves = ItemsOf(player).Items(PlayerInventories.Gloves).FirstOrDefault();
        if (gloves is null || IsInactive(player, gloves.Id)
            || !HasModStat(player, gloves.Item, Stat.LocalDisplayTriggerSocketedCursesOnCastingCursePctChance))
            return;
        using var mutation = ProjectileMutation(player, advance: false);
        if (!current() || !CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || player.PendingTransfer is not null || player.PlayerLife == 0 || InTown(player)) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        double now = AreaTime(player);
        var origin = player.Walk.Position(now);
        var aimed = player.Area.Monsters.GetValueOrDefault(target);
        if (aimed is { Hostile: true, Dead: false, Life: > 0 })
            aim = aimed.Walk.Position(now);
        else target = 0;

        // These casts release in socket order during the manual cast's windup and use their own costs and timers.
        bool anyTriggered = false;
        foreach (var source in PlayerSkillSourcesLocked(player).Where(s => s.Active && s.Id != sourceSkill && s.Identity.Host == gloves.Id
            && s.SourceGem is not null && CurseCatalog.All.ContainsKey(SkillsFor(player).EffectId(s.Effect) ?? ""))
            .OrderBy(s => s.Identity.Socket))
        {
            var gem = SupportedSkill(player, source.Id);
            if (GloveCurseTrigger(gem) is null || !TriggeredSpellExecutable(player, source.Id, gem)
                || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || CooldownForSkill(player, source.Id) is not { } cooldown) continue;
            var definition = CurseCatalog.All[SkillsFor(player).EffectId(gem.Effect)!];
            uint marked = definition.Mark && target == 0
                ? PlacedSpellTarget(player, aim, 60, now).Key : target;
            if (definition.Mark && marked == 0) continue;
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, gem.Effect) != true) continue;
            ticket.CommitNativeUse(player, source.Id);
            ApplyCurseTargetsLocked(player, source.Id, gem, definition, aim, marked, now, CharacterPlayerStats(player),
                cascadeFrom: origin);

            var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
                targetObjectId: definition.Mark ? marked : null,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Vixen's Entrapment triggers socketed curse"));
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Vixen's Entrapment curse cost"));
            anyTriggered = true;
        }
        if (anyTriggered)
        {
            session.Enqueue(() => SendNativeCooldownRefresh(player));
            session.Enqueue(() => EnemyDebuffsTick(player, now));
        }
    }

    static void TriggerEnduranceLossWarcryLocked(Player player, double now)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        var shield = ItemsOf(player).Items(PlayerInventories.Offhand1).FirstOrDefault();
        if (shield is null || !HasModStat(player, shield.Item, Stat.TriggerSocketedWarcryWhenEnduranceChargeExpiresOrConsumedPctChance)
            || IsInactive(player, shield.Id)) return;

        var state = LinkedTriggersOf(player);
        if (now < state.EnduranceLossWarcryReadyAt) return;
        var skills = SkillsFor(player);
        var cries = GemSkillEffects(player).Where(skill => skills.IsWarcry(skill.Effect))
            .Select(skill => (skill.Id, Gem: SupportedSkill(player, skill.Id)))
            .Where(skill => skill.Gem.Host == shield.Id && EnduranceLossWarcryExecutable(skill.Gem)).ToArray();
        var key = (shield.Id, -1, "EnduranceLossWarcry");
        int next = state.Rotation.GetValueOrDefault(key).Next;
        for (int i = 0; i < cries.Length; i++)
        {
            int index = (next + i) % cries.Length;
            var (id, gem) = cries[index];
            if (gem.Supports.FirstOrDefault(s => SupportHas(s, Stat.UniqueSocketedWarcryTriggered)) is not { } source
                || GemSkillInstanceDisabled(player, gem.Effect, id, triggered: true) is not null
                || CooldownForSkill(player, id) is not { } cooldown
                || !TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, id, null, reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, gem.Effect) != true) continue;

            int supportCooldown = skills.CooldownMs(source.Gem.Effect, source.Gem.Level);
            state.EnduranceLossWarcryReadyAt = now + supportCooldown / 1000.0;
            state.Rotation[key] = (null, (index + 1) % cries.Length);
            ticket.CommitNativeUse(player, id);
            UseWarcry(player, gem.Effect, gem.Stats, id, triggered: true);

            var (x, y) = player.Walk.Position(now);
            var action = InstanceProtocol.InstantAction(player.Id, id, x, y,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Eternal Apple triggers socketed warcry"));
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Eternal Apple warcry cost"));
            session.Enqueue(() => SendNativeCooldownRefresh(player));
            break;
        }
    }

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
    static LinkedSpell[] CaptureItemTriggeredSpells(Player player, uint host, uint spellFlag) =>
        [.. GemSkillEffects(player).Select(s => new LinkedSpell(s.Id, SupportedSkill(player, s.Id)))
            .Where(s => s.Gem.Host == host && TriggeredSpellExecutable(player, s.Skill, s.Gem)
                && s.Gem.Supports.Any(trigger => SupportHas(trigger, spellFlag)))];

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
