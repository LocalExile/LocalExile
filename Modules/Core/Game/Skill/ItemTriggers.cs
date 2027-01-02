using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static bool EnduranceLossWarcryExecutable(Player player, ushort skillId, SupportedGem gem) =>
        TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.WarcryItem);

    static void ApplyTrapTriggerHexesLocked(Player player, SpawnedMonster enemy, double now,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        var skills = SkillsFor(player);
        foreach (var skill in GemSkillEffects(player))
        {
            if (skill.Gem == 0 || !CurseCatalog.Hex(skills.EffectId(skill.Effect))) continue;
            var gem = SupportedSkill(player, skill.Id);
            if (gem.RequirementsMet && gem.Stats.GetValueOrDefault(Stat.HexAppliedWhenTrapTriggers) > 0
                && gem.Supports.Count(s => s.Effect.Added.Contains(36)) == 1
                && ActorSkillInstanceDisabled(player, skill.Effect, skill.Id) is null)
                ApplyCurseLocked(player, enemy, skill.Id, now, aura: false, gem, playerStats, 0, 1, fromPlacement: true);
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
            if (GloveCurseTrigger(gem) is null
                || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || CooldownForSkill(player, source.Id) is not { } cooldown) continue;
            var definition = CurseCatalog.All[SkillsFor(player).EffectId(gem.Effect)!];
            uint marked = definition.Mark && target == 0
                ? PlacedSpellTarget(player, aim, 60, now).Key : target;
            if (definition.Mark && marked == 0) continue;
            var release = PrepareTriggeredPayload(player, session, source.Id, aim, () => true, triggerTarget: marked,
                options: new() { CurseCascadeFrom = origin, At = now, WrapTriggerbots = false });
            if (release is null) continue;
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, gem.Effect) != true) continue;
            ticket.CommitNativeUse(player, source.Id);
            release();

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
        if (!CurrentGameWork || !CurrentGameRules || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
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
            .Where(skill => skill.Gem.Host == shield.Id && EnduranceLossWarcryExecutable(player, skill.Id, skill.Gem)).ToArray();
        var key = (shield.Id, -1, "EnduranceLossWarcry");
        int next = state.Rotation.GetValueOrDefault(key).Next;
        for (int i = 0; i < cries.Length; i++)
        {
            int index = (next + i) % cries.Length;
            var (id, gem) = cries[index];
            if (gem.Supports.FirstOrDefault(s => SupportHas(s, Stat.UniqueSocketedWarcryTriggered)) is not { } source
                || GemSkillInstanceDisabled(player, gem.Effect, id, triggered: true) is not null
                || CooldownForSkill(player, id) is not { } cooldown) continue;

            bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && !player.Paused
                && player.PendingTransfer is null && player.PlayerLife > 0;
            var release = PrepareTriggeredPayload(player, session, id, player.Walk.Position(now), Current,
                options: new() { WrapTriggerbots = false, At = now }, family: TriggerSourceFamily.WarcryItem);
            if (release is null) continue;
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, id, null, reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, gem.Effect) != true) continue;

            int supportCooldown = skills.CooldownMs(source.Gem.Effect, source.Gem.Level);
            // The item's own trigger cooldown, which recovers like any other; the warcry's is kept by its use above.
            var recoveryStats = CharacterPlayerStats(player);
            double recovery = TriggerCooldownRate(player, recoveryStats, gem);
            state.EnduranceLossWarcryReadyAt = now + SingleUseCooldown.EffectiveSeconds(supportCooldown, recovery);
            state.Rotation[key] = (null, (index + 1) % cries.Length);
            // General's Cry's synthetic native action crashes in both networking modes, including on peers.
            // Synchronize its spent cooldown without sending 0x01ce; its warcry and Mirage Warriors still run.
            bool skipAction = IsGeneralsCryEffect(skills.EffectId(gem.Effect));
            ticket.CommitNativeUse(player, id, synchronizeProgress: skipAction);
            release();

            if (!skipAction)
            {
                var (x, y) = player.Walk.Position(now);
                var action = InstanceProtocol.InstantAction(player.Id, id, x, y,
                    sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                    flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
                session.Enqueue(() => SendWorldRecord(player, player.Id, action,
                    "0x01ce Eternal Apple triggers socketed warcry"));
            }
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
    static LinkedSpell[] CaptureItemTriggeredSpells(Player player, uint host, Func<GemSupports.Applied, bool> matches) =>
        [.. GemSkillEffects(player).Select(s => new LinkedSpell(s.Id, SupportedSkill(player, s.Id)))
            .Where(s => s.Gem.Host == host && TriggeredSpellExecutable(player, s.Skill, s.Gem) && s.Gem.Supports.Any(matches))];

    static LinkedSpell[] CaptureItemTriggeredSpells(Player player, uint host, uint spellFlag) =>
        CaptureItemTriggeredSpells(player, host, trigger => SupportHas(trigger, spellFlag));

    public const string TriggeredIntimidatingCryEffect = "IntimidayingCryTriggered";
    const string UniqueWeaponTriggerSupport = "UniqueWeaponTrigger";
    const string SocketedFireOnHitSupport = "SupportTriggerFireSpellOnHit";
    const string UnarmedMeleeCriticalSupport = "SupportTriggerSpellOnUnarmedMeleeCriticalHit";

    static bool IsMoonbenderWarp(WornGrantedSkills.Grant grant) =>
        grant.ModId is "TriggeredLightningWarpUnique__1__" or "TriggeredLightningWarpUnique__1Royale";

    static bool IsMoonbenderGrant(WornGrantedSkills.Grant grant) =>
        IsMoonbenderWarp(grant) || grant.ModId == "LightningWarpSkillUniqueOneHandAxe8";

    internal sealed record WeaponHitTrigger(LinkedTriggerSource Source, int Chance, uint Host, string Family,
        uint SupportFlag, GemSourceLifetimes.SourceLifetime? WornLifetime = null, bool CriticalOnly = false,
        string? DirectEffect = null, AttackHand Hand = AttackHand.Main, bool IsIntimidatingCry = false);

    static WeaponHitTrigger[]? CaptureWeaponHitTriggers(Player player, ushort skill, AttackHand hand,
        SkillCatalog.Unarmed weapon, SkillCatalog.Unarmed? secondWeapon = null, bool allowUnarmedCritical = true,
        bool meleeHit = true)
    {
        WeaponHitTrigger? first = null;
        List<WeaponHitTrigger>? multiple = null;
        Capture(hand == AttackHand.Off ? PlayerInventories.Offhand1 : PlayerInventories.Weapon1, weapon);
        if (secondWeapon is not null) Capture(PlayerInventories.Offhand1, secondWeapon);
        if (meleeHit && PassiveMoltenBurstSource(player) is { PassiveGrant: { } pgrant } source)
        {
            var gem = SupportedSkill(player, source.Id);
            int chance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnMeleeHitPct, 100);
            Add(new(Source([new(source.Id, gem)]), chance, pgrant.Host, "Molten Burst",
                0, CaptureGemSourceLifetimeLocked(player, source), DirectEffect: TriggeredMoltenStrikeEffect, Hand: hand));
        }
        return first is null ? null : multiple?.ToArray() ?? [first];

        void Add(WeaponHitTrigger trigger)
        {
            if (first is null) first = trigger;
            else (multiple ??= [first]).Add(trigger);
        }

        LinkedTriggerSource Source(LinkedSpell[] spells) =>
            new(skill, SupportedSkill(player, skill), spells, player.ProjectileEpoch, CombatLifetime);

        void AddSocketed(uint host, int chance, string family, uint flag,
            Func<GemSupports.Applied, bool> matches, bool criticalOnly = false)
        {
            var spells = CaptureItemTriggeredSpells(player, host, matches);
            if (spells.Length != 0)
                Add(new(Source(spells), chance, host, family, flag, CriticalOnly: criticalOnly));
        }

        void Capture(byte row, SkillCatalog.Unarmed swinging)
        {
            if (swinging.ItemClass is null && swinging.Melee && allowUnarmedCritical)
            {
                var equipment = ItemsOf(player).EquipmentSnapshot();
                for (int i = 0; i < equipment.Count; i++)
                {
                    var (slot, body) = equipment[i];
                    if (slot != PlayerInventories.BodyArmour) continue;
                    if (PlainItemSum(body.Item, ItemsFor(player).Mods)
                            .GetValueOrDefault(Stat.BodyArmourTriggerSocketedSpellOnUnarmedMeleeCriticalHitCooldown) > 0
                        && !IsInactive(player, body.Id))
                        AddSocketed(body.Id, 100, "Seven Teachings", Stat.SpellIsTriggeredOnHit,
                            static support => support.Effect.Id == UnarmedMeleeCriticalSupport, criticalOnly: true);
                    break;
                }
                return;
            }
            var local = swinging.LocalSources;
            int mjolner = local?.GetValueOrDefault(Stat.LocalUniqueAttacksCastSocketedLightningSpellsPct) ?? 0;
            int moonbender = local?.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXLightningWarpOnHitWithThisWeapon) ?? 0;
            int runesmith = local?.GetValueOrDefault(Stat.LocalWeaponTriggerSocketedFireSpellOnHitDisplayCooldown) ?? 0;
            int lightningBolt = swinging.Melee
                ? local?.GetValueOrDefault(Stat.LocalUniqueCastLightningBoltOnMeleeHitPct) ?? 0 : 0;
            int saviour = local?.GetValueOrDefault(Stat.SummonMirageWarriorOnCrit) ?? 0;
            int warding = swinging.Melee ? local?.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXCurseNovaOnHitWhileCursed) ?? 0 : 0;
            int fieryImpact = swinging.Melee ? local?.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXFieryImpactOnMeleeHitWithThisWeapon) ?? 0 : 0;
            int moltenBurst = meleeHit ? local?.GetValueOrDefault(Stat.LocalDisplayMoltenBurstOnMeleeHitPct) ?? 0 : 0;
            int hitCry = local?.GetValueOrDefault(Stat.LocalUseSkillOnHitPct) ?? 0;
            if (mjolner <= 0 && moonbender <= 0 && runesmith <= 0 && lightningBolt <= 0 && saviour <= 0
                && warding <= 0 && fieryImpact <= 0 && moltenBurst <= 0 && hitCry <= 0
                || ItemsOf(player).Items(row).FirstOrDefault() is not { } host || IsInactive(player, host.Id))
                return;

            if (warding > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { EffectId: ElementalWardingEffect } grant && grant.Host == host.Id) is { } wardingSrc)
            {
                var gem = SupportedSkill(player, wardingSrc.Id);
                int chance = gem.Stats.GetValueOrDefault(Stat.CastOnMeleeHitIfCursedPct);
                if (chance > 0)
                    Add(new(Source([new(wardingSrc.Id, gem)]), chance, host.Id, "Elemental Warding",
                        0, CaptureGemSourceLifetimeLocked(player, wardingSrc), DirectEffect: ElementalWardingEffect,
                        Hand: row is PlayerInventories.Offhand1 or PlayerInventories.Offhand2 ? AttackHand.Off : AttackHand.Main));
            }
            if (fieryImpact > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { EffectId: FieryImpactEffect } grant && grant.Host == host.Id) is { } fierySrc)
            {
                int chance = local?.GetValueOrDefault(Stat.LocalUseSkillOnMeleeHitPct) ?? 0;
                if (chance > 0)
                {
                    var gem = SupportedSkill(player, fierySrc.Id);
                    Add(new(Source([new(fierySrc.Id, gem)]), chance, host.Id, "Fiery Impact",
                        0, CaptureGemSourceLifetimeLocked(player, fierySrc), DirectEffect: FieryImpactEffect,
                        Hand: row is PlayerInventories.Offhand1 or PlayerInventories.Offhand2 ? AttackHand.Off : AttackHand.Main));
                }
            }
            if (moltenBurst > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { EffectId: TriggeredMoltenStrikeEffect } grant && grant.Host == host.Id) is { } moltenSrc)
            {
                var gem = SupportedSkill(player, moltenSrc.Id);
                int chance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnMeleeHitPct);
                if (chance <= 0) chance = moltenBurst;
                if (chance > 0)
                    Add(new(Source([new(moltenSrc.Id, gem)]), chance, host.Id, "Molten Burst",
                        0, CaptureGemSourceLifetimeLocked(player, moltenSrc), DirectEffect: TriggeredMoltenStrikeEffect,
                        Hand: row is PlayerInventories.Offhand1 or PlayerInventories.Offhand2 ? AttackHand.Off : AttackHand.Main));
            }
            if (hitCry > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { EffectId: TriggeredIntimidatingCryEffect } grant && grant.Host == host.Id) is { } cry)
            {
                var cryGem = SupportedSkill(player, cry.Id);
                if (cryGem.RequirementsMet)
                    Add(new(Source([new(cry.Id, cryGem)]), hitCry, host.Id, "Intimidating Cry",
                        Stat.SkillHasTriggerFromUniqueItem, CaptureGemSourceLifetimeLocked(player, cry),
                        IsIntimidatingCry: true));
            }

            if (saviour > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { } grant && grant.Host == host.Id
                    && grant.EffectId == UniqueMirageWarriorsEffect) is { } reflection)
            {
                var gem = SupportedSkill(player, reflection.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, reflection.Id, triggered: true) is null)
                    Add(new(Source([new(reflection.Id, gem)]), saviour, host.Id, UniqueMirageWarriorsEffect,
                        Stat.SummonMirageWarriorOnCrit, CaptureGemSourceLifetimeLocked(player, reflection), CriticalOnly: true));
            }

            if (lightningBolt > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { } grant && grant.Host == host.Id
                    && grant.EffectId == LightningBoltOnHitEffect) is { } bolt)
            {
                var gem = SupportedSkill(player, bolt.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, bolt.Id, triggered: true) is null)
                    Add(new(Source([new(bolt.Id, gem)]), lightningBolt, host.Id, LightningBoltOnHitEffect,
                        Stat.LocalUniqueCastLightningBoltOnMeleeHitPct, CaptureGemSourceLifetimeLocked(player, bolt)));
            }

            if (moonbender > 0 && PlayerSkillSourcesLocked(player).FirstOrDefault(source => source.Active
                    && source.WornGrant is { } grant && grant.Host == host.Id && IsMoonbenderWarp(grant)) is { } warp)
            {
                var gem = SupportedSkill(player, warp.Id);
                if (TriggeredSpellExecutable(player, warp.Id, gem) && gem.Supports.Any(
                        support => support.Effect.Id == UniqueWeaponTriggerSupport
                            && SupportHas(support, Stat.SkillHasTriggerFromUniqueItem)))
                    Add(new(Source([new(warp.Id, gem)]), 100, host.Id, "Moonbender's Wing",
                        Stat.SkillHasTriggerFromUniqueItem, CaptureGemSourceLifetimeLocked(player, warp)));
            }
            if (mjolner > 0)
                AddSocketed(host.Id, mjolner, "Mjolner", Stat.UniqueMjolnerLightningSpellsTriggered,
                    static support => SupportHas(support, Stat.UniqueMjolnerLightningSpellsTriggered));
            if (runesmith > 0)
                AddSocketed(host.Id, 100, "Runesmith Fire", Stat.SpellIsTriggeredOnHit,
                    static support => support.Effect.Id == SocketedFireOnHitSupport);
        }
    }

    static void ReleaseWeaponHitTriggers(Player player, WeaponHitTrigger[] triggers, SpawnedMonster target, double at,
        bool critical = false, (bool Hit, bool Critical)? mainHand = null, (bool Hit, bool Critical)? offHand = null)
    {
        if (!target.Hostile || target.Invulnerable) return;
        var session = ProjectilesFor(player);
        foreach (var trigger in triggers)
        {
            var source = trigger.Source;
            var contact = trigger.Hand == AttackHand.Main ? mainHand : trigger.Hand == AttackHand.Off ? offHand : null;
            if (contact is { Hit: false } || trigger.CriticalOnly && !(contact?.Critical ?? critical)
                || !session.Active || !LinkedSourceCurrent(player, source)
                || trigger.WornLifetime is { } lifetime && !player.GemSourceLifetimes.IsCurrent(lifetime)) continue;
            if (trigger.DirectEffect == ElementalWardingEffect)
            {
                ReleaseElementalWardingLocked(player, session, source.Spells[0].Skill, trigger.Host, target.Walk.Position(at), at);
                continue;
            }
            if (trigger.DirectEffect == FieryImpactEffect)
            {
                if (RandomRolls.Chance(trigger.Chance, 100, AreaRng(player)))
                    ReleaseFieryImpactLocked(player, session, source.Spells[0].Skill, trigger.Host, trigger.Hand, target.Walk.Position(at), at);
                continue;
            }
            if (trigger.DirectEffect == TriggeredMoltenStrikeEffect)
            {
                if (RandomRolls.Chance(trigger.Chance, 100, AreaRng(player)))
                    ReleaseMoltenBurstLocked(player, session, source.Spells[0].Skill, trigger.Host, trigger.Hand, target.Walk.Position(at), at);
                continue;
            }
            if (!RandomRolls.Chance(trigger.Chance, 100, AreaRng(player))) continue;
            if (trigger.Family == LightningBoltOnHitEffect && source.Spells.Length > 0)
            {
                var bolt = source.Spells[0];
                ExecuteItemSpellBurstLocked(player, bolt.Skill, bolt.Gem, LightningBoltOnHitEffect,
                    target.Walk.Position(at), at, extraFireFlat: 0, baseRadius: 18);
                continue;
            }
            if (trigger.Family == UniqueMirageWarriorsEffect && source.Spells.Length > 0)
            {
                QueueSaviourReflectionLocked(player, source.Skill, source.Gem, source.Spells[0].Gem,
                    target.Walk.Position(at));
                continue;
            }
            if (trigger.IsIntimidatingCry)
            {
                ReleaseTriggeredIntimidatingCryLocked(player, session, source.Spells[0], at);
                continue;
            }
            ReleaseLinkedSpell(player, session, source, trigger.Family, target.Walk.Position(at), at,
                trigger.SupportFlag, rotation: (trigger.Host, -1));
        }
    }

    static void ReleaseTriggeredIntimidatingCryLocked(Player player, ProjectileSession session, LinkedSpell spell, double at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        var gem = SupportedSkill(player, spell.Skill);
        if (gem.Effect != spell.Gem.Effect || !gem.RequirementsMet
            || GemSkillInstanceDisabled(player, gem.Effect, spell.Skill, triggered: true) is not null
            || CooldownForSkill(player, spell.Skill) is not { } cooldown) return;
        if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                null, true, null, spell.Skill, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                cooldownAt: at)
            || ticket?.TryExecute(player, gem.Effect) != true) return;

        CommitItemTrigger(player, spell.Skill, ticket);
        ApplyIntimidatingCryLocked(player, gem.Stats, CharacterPlayerStats(player), at, applyMovementBuff: true, skillId: spell.Skill);

        var pos = player.Walk.Position(at);
        var action = InstanceProtocol.InstantAction(player.Id, spell.Skill, pos.X, pos.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, "0x01ce item on-hit Intimidating Cry");
        if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
            session.Enqueue(() => SendSkillCost(player, paid.Life, "item on-hit Intimidating Cry cost"));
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
        (int X, int Y) aim, string label, uint targetId = 0, bool announce = false,
        TriggerSourceFamily family = TriggerSourceFamily.ItemGrant, bool poetWarpArt = false)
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
            CooldownUseTicket? ticket = null;
            // announce is true for worn Consecrate/StormCascade triggers (0x01ce action record); other stored item
            // triggers stay silent. The token binds that sequence for action-matched segment routes (Flame Dash 0x02c8).
            var actionToken = new TriggeredActionToken();
            var release = PrepareTriggeredPayload(player, session, spell.Skill, aim, Current, triggerTarget: targetId,
                family: family,
                options: new()
                {
                    ActionToken = actionToken,
                    WarpArtSource = poetWarpArt ? WarpTrigger.PoetsPen : null,
                    FrostblinkRecovery = bonus =>
                    {
                        if (ticket is { } use) ApplyFrostblinkCooldownRecovery(player, spell.Skill, use, bonus);
                    },
                });
            if (release is null || !TryBeginCooldownUseCore(player, spell.Gem.Effect, cooldown, instant: true, () => { },
                    out ticket, null, true, null, spell.Skill, Current,
                    reserveAttack: false, triggered: true, advanceProjectiles: false)
                || ticket?.TryExecute(player, spell.Gem.Effect) != true) return false;
            bool lockstep = player.Connection.LockstepClient;
            ticket.CommitNativeUse(player, spell.Skill, synchronizeProgress: !announce || !lockstep);
            if (announce)
            {
                ushort sequence = NextLockstepSequence(player);
                if (!lockstep) sequence &= 0x7fff;
                actionToken.Bind(sequence);
                session.World(player.Id, InstanceProtocol.InstantAction(player.Id, spell.Skill, aim.X, aim.Y,
                    sequence: sequence, flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true),
                    $"0x01ce {label} triggers skill 0x{spell.Skill:x4} at {aim}");
                if (!lockstep || ticket.CooldownReset) session.Enqueue(() => SendNativeCooldownRefresh(player));
            }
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
        SocketedItemTriggerSpell[] spells, string family, (int X, int Y) aim,
        TriggerSourceFamily sourceFamily = TriggerSourceFamily.Spell)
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
                if (!TryReleaseStoredItemSpell(player, session, spells[index], aim, label,
                    family: sourceFamily, poetWarpArt: family == PoetsPenFamily)) continue;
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
